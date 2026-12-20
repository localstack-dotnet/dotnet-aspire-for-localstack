using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace LocalStack.Tools;

internal static class ConsumerVerification
{
    private const string Library = "Aspire.Hosting.LocalStack.dll";
    private const string Fixture = "tests/compatibility/LocalStack.Consumer";
    private static readonly string[] FixtureFiles = ["LocalStack.Consumer.csproj", "Directory.Packages.props", "Program.cs"];

    private static readonly string[] RequiredArchiveAssets = ["README.md", "LICENSE", "localstack-dotnet-square.png"];

    internal static async Task<int> RunAsync(string root, string packages, string outputPath, CancellationToken cancellationToken)
    {
        var packageId = await ToolApp.ReadProjectPropertyAsync(Path.Combine(root, ToolApp.HostingProject), "PackageId", cancellationToken).ConfigureAwait(false);
        var aspireVersion = await ToolApp.ReadProjectPropertyAsync(Path.Combine(root, "Directory.Packages.props"), "AspireVersion", cancellationToken).ConfigureAwait(false);
        var sqsVersion = await ReadPackageVersionAsync(Path.Combine(root, "Directory.Packages.props"), "AWSSDK.SQS", cancellationToken).ConfigureAwait(false);
        var targets = (await ToolApp.ReadProjectPropertyAsync(Path.Combine(root, "Directory.Build.props"), "AllTargetFrameworks", cancellationToken).ConfigureAwait(false))
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var (archive, version) = await FindPackageAsync(packages, packageId, cancellationToken).ConfigureAwait(false);
        await VerifyArchiveAsync(archive, packageId, version, targets, cancellationToken).ConfigureAwait(false);
        var output = ToolApp.NewOutput(outputPath);
        var scratch = Directory.CreateTempSubdirectory("localstack-consumer-");
        try
        {
            var sdkFamily = await ResolveConsumerSdkAsync(root, scratch.FullName, output, cancellationToken).ConfigureAwait(false);
            var framework = ResolveConsumerFramework(targets, sdkFamily);
            var feed = Path.Combine(scratch.FullName, "feed");
            Directory.CreateDirectory(feed);
            File.Copy(archive, Path.Combine(feed, Path.GetFileName(archive)));
            var (candidate, language) = await BuildAsync(root, scratch.FullName, output, version, aspireVersion, sqsVersion, framework, feed, packageId, cancellationToken).ConfigureAwait(false);
            var candidateDirectory = Path.GetDirectoryName(candidate)!;
            var caller = Path.GetFileName(candidate);
            var cached = Path.Combine(scratch.FullName, "candidate-packages", packageId.ToLowerInvariant(), version.ToLowerInvariant());
            var checksum = Path.Combine(cached, $"{packageId.ToLowerInvariant()}.{version.ToLowerInvariant()}.nupkg.sha512");
            var saved = await VerifyHashControlsAsync(archive, checksum, cancellationToken).ConfigureAwait(false);
            var bytes = await ReadEntryAsync(archive, $"lib/{framework}/{Library}", cancellationToken).ConfigureAwait(false);
            var expected = Convert.ToHexString(SHA256.HashData(bytes));
            var assetsPath = Path.Combine(scratch.FullName, "candidate", "obj", "project.assets.json");
            await VerifyResolvedAssembliesAsync(assetsPath, candidateDirectory, packageId, version, framework, expected, cancellationToken)
                .ConfigureAwait(false);

            var emptyAws = Path.Combine(scratch.FullName, "empty-aws");
            await File.WriteAllTextAsync(emptyAws, string.Empty, cancellationToken).ConfigureAwait(false);
            await RunCallerAsync(candidate, expected, emptyAws, Path.Combine(output, "source-run.log"), cancellationToken).ConfigureAwait(false);

            // The same caller must fail once the candidate library is gone, so the run above proves that assembly loaded.
            var staging = Path.Combine(scratch.FullName, "candidate-without-library");
            ProcessRunner.CopyDirectory(candidateDirectory, staging);
            var stagedCaller = Path.Combine(staging, caller);
            File.Delete(Path.Combine(staging, Library));
            using (var missingTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                missingTimeout.CancelAfter(TimeSpan.FromSeconds(30));
                var missingInfo = CreateCallerProcess(staging, stagedCaller, expected, emptyAws);
                var result = await ProcessRunner.RunAsync(missingInfo, null,
                    Path.Combine(output, "missing-assembly-negative.log"), echo: true, missingTimeout.Token).ConfigureAwait(false);
                if (result.ExitCode == 0
                    || result.Output.Contains("ABI_OK", StringComparison.Ordinal)
                    || result.Output.Contains("ROUNDTRIP_OK", StringComparison.Ordinal))
                {
                    throw new InvalidDataException("The missing-candidate negative control unexpectedly passed.");
                }
            }

            var evidence = new JsonObject
            {
                ["candidate_package"] = version,
                ["sdk_family"] = sdkFamily,
                ["target_framework"] = framework,
                ["language"] = "C#" + language,
                ["package_sha512_verified"] = true,
                ["archive_verified"] = true,
                ["archive_frameworks"] = new JsonArray([.. targets.Select(target => JsonValue.Create(target))]),
                ["resolved_assemblies_verified"] = true,
                ["source_consumer"] = "passed",
                ["sdk_roundtrip"] = "passed",
                ["candidate_package_sha512"] = saved.Trim(),
                ["loaded_library_sha256"] = expected,
                ["package_hash_negative"] = true,
                ["missing_candidate_negative"] = true,
            };
            await File.WriteAllTextAsync(Path.Combine(output, "result.json"), evidence.ToJsonString(), cancellationToken).ConfigureAwait(false);
            return 0;
        }
        finally
        {
            scratch.Delete(recursive: true);
        }
    }

    private static string ResolveConsumerFramework(string[] targets, string sdkFamily)
    {
        var framework = "net" + sdkFamily;
        return targets.Contains(framework, StringComparer.Ordinal)
            ? framework
            : throw new InvalidDataException($"The package does not target {framework}, the framework exercised by the consumer SDK.");
    }

    internal static async Task VerifyArchiveAsync(
        string archive, string packageId, string version, IReadOnlyList<string> expectedFrameworks, CancellationToken cancellationToken)
    {
        var package = await ZipFile.OpenReadAsync(archive, cancellationToken).ConfigureAwait(false);
        await using var packageLifetime = package.ConfigureAwait(false);
        if (expectedFrameworks.Select(framework => $"lib/{framework}/{Library}").FirstOrDefault(entry => package.GetEntry(entry) is null) is { } missingEntry)
        {
            throw new InvalidDataException($"The packed archive is missing '{missingEntry}'.");
        }

        if (RequiredArchiveAssets.FirstOrDefault(asset => package.GetEntry(asset) is null) is { } missingAsset)
        {
            throw new InvalidDataException($"The packed archive is missing required asset '{missingAsset}'.");
        }

        var spec = package.Entries.Single(entry => entry.FullName.EndsWith(".nuspec", StringComparison.Ordinal));
        var stream = await spec.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var streamLifetime = stream.ConfigureAwait(false);
        var document = await XDocument.LoadAsync(stream, LoadOptions.None, cancellationToken).ConfigureAwait(false);
        var metadata = document.Root?.Elements().Single(element => element.Name.LocalName == "metadata")
            ?? throw new InvalidDataException("The packed nuspec is missing metadata.");
        var actualId = metadata.Elements().Single(element => element.Name.LocalName == "id").Value;
        var actualVersion = metadata.Elements().Single(element => element.Name.LocalName == "version").Value;
        if (!string.Equals(actualId, packageId, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(actualVersion, version, StringComparison.Ordinal))
        {
            throw new InvalidDataException($"The packed nuspec identity '{actualId} {actualVersion}' does not match '{packageId} {version}'.");
        }

        var groups = metadata.Elements().FirstOrDefault(element => element.Name.LocalName == "dependencies")?
            .Elements().Where(element => element.Name.LocalName == "group").ToArray() ?? [];
        if (groups.Length == 0)
        {
            throw new InvalidDataException("The packed nuspec declares no dependency groups.");
        }

        foreach (var group in groups)
        {
            var dependencyIds = group.Elements().Where(element => element.Name.LocalName == "dependency")
                .Select(element => element.Attribute("id")?.Value ?? string.Empty).ToArray();
            if (dependencyIds.Any(id => id.StartsWith("LocalStack.Client", StringComparison.OrdinalIgnoreCase)
                    || id.StartsWith("Aspire.Hosting.Azure", StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidDataException("The packed nuspec must not depend on LocalStack.Client or Aspire.Hosting.Azure.");
            }

            if (!dependencyIds.Contains("Aspire.Hosting", StringComparer.OrdinalIgnoreCase)
                || !dependencyIds.Contains("Aspire.Hosting.AWS", StringComparer.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("The packed nuspec must depend on Aspire.Hosting and Aspire.Hosting.AWS.");
            }
        }
    }

    internal static async Task VerifyResolvedAssembliesAsync(
        string assetsPath, string outputDirectory, string packageId, string version, string framework,
        string expectedLibrarySha256, CancellationToken cancellationToken)
    {
        var assets = JsonNode.Parse(await File.ReadAllTextAsync(assetsPath, cancellationToken).ConfigureAwait(false))
            ?? throw new InvalidDataException("project.assets.json is empty.");
        var libraries = assets["libraries"]?.AsObject()
            ?? throw new InvalidDataException("project.assets.json is missing libraries.");
        var key = $"{packageId}/{version}";
        if (libraries[key]?["type"]?.GetValue<string>() != "package")
        {
            throw new InvalidDataException($"Consumer did not resolve '{key}' as a NuGet package.");
        }

        if (libraries.Any(entry => entry.Key.StartsWith("LocalStack.Client/", StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidDataException("Consumer transitively resolved LocalStack.Client.");
        }

        var target = assets["targets"]?.AsObject().SingleOrDefault(entry =>
            entry.Key.Equals(framework, StringComparison.Ordinal) || entry.Key.StartsWith(framework + "/", StringComparison.Ordinal)).Value?.AsObject()
            ?? throw new InvalidDataException($"project.assets.json is missing target '{framework}'.");
        var runtime = target[key]?["runtime"]?.AsObject();
        if (runtime is null || !runtime.ContainsKey($"lib/{framework}/{Library}"))
        {
            throw new InvalidDataException($"Target '{framework}' does not select 'lib/{framework}/{Library}' from '{key}'.");
        }

        var resolvedLibrary = Path.Combine(outputDirectory, Library);
        if (!File.Exists(resolvedLibrary)
            || Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(resolvedLibrary, cancellationToken).ConfigureAwait(false))) != expectedLibrarySha256)
        {
            throw new InvalidDataException("The candidate output contains a different library assembly.");
        }

        string[] requiredAssemblies = ["Aspire.Hosting.dll", "Aspire.Hosting.AWS.dll"];
        if (requiredAssemblies.FirstOrDefault(required => !File.Exists(Path.Combine(outputDirectory, required))) is { } missingDependency)
        {
            throw new InvalidDataException($"The candidate output is missing resolved dependency '{missingDependency}'.");
        }

        if (Directory.EnumerateFiles(outputDirectory, "LocalStack.Client*.dll").Any())
        {
            throw new InvalidDataException("The candidate output unexpectedly contains LocalStack.Client.");
        }
    }

    private static async Task<string> ResolveConsumerSdkAsync(string root, string scratch, string output, CancellationToken cancellationToken)
    {
        File.Copy(Path.Combine(root, Fixture, "global.json"), Path.Combine(scratch, "global.json"));
        var sdk = await ProcessRunner.RunAsync(ProcessRunner.Create("dotnet", scratch, ["--version"]), null,
            Path.Combine(output, "sdk.log"), echo: true, cancellationToken).ConfigureAwait(false);
        return sdk.ExitCode == 0 && Version.TryParse(sdk.Output.Trim(), out var sdkVersion)
            ? sdkVersion.ToString(2)
            : throw new InvalidDataException("The SDK pinned by the external fixture could not be resolved. See sdk.log.");
    }

    internal static async Task VerifyPackageHashAsync(string archive, string checksum, CancellationToken cancellationToken)
    {
        var expected = Convert.ToBase64String(SHA512.HashData(await File.ReadAllBytesAsync(archive, cancellationToken).ConfigureAwait(false)));
        if ((await File.ReadAllTextAsync(checksum, cancellationToken).ConfigureAwait(false)).Trim() != expected)
        {
            throw new InvalidDataException("The restored candidate differs from the supplied package archive.");
        }
    }

    private static async Task<string> VerifyHashControlsAsync(string archive, string checksum, CancellationToken cancellationToken)
    {
        await VerifyPackageHashAsync(archive, checksum, cancellationToken).ConfigureAwait(false);
        var saved = await File.ReadAllTextAsync(checksum, cancellationToken).ConfigureAwait(false);
        try
        {
            await File.WriteAllTextAsync(checksum, "deliberately-invalid-checksum", cancellationToken).ConfigureAwait(false);
            try
            {
                await VerifyPackageHashAsync(archive, checksum, cancellationToken).ConfigureAwait(false);
            }
            catch (InvalidDataException)
            {
                return saved;
            }

            throw new InvalidDataException("The package-checksum negative control unexpectedly passed.");
        }
        finally
        {
            await File.WriteAllTextAsync(checksum, saved, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private static async Task<(string Path, string Version)> FindPackageAsync(string directory, string packageId, CancellationToken cancellationToken)
    {
        var matches = new List<(string Path, string Version)>();
        foreach (var path in Directory.EnumerateFiles(directory, "*.nupkg"))
        {
            var package = await ZipFile.OpenReadAsync(path, cancellationToken).ConfigureAwait(false);
            await using var packageLifetime = package.ConfigureAwait(false);
            var spec = package.Entries.Single(entry => entry.FullName.EndsWith(".nuspec", StringComparison.Ordinal));
            var stream = await spec.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var streamLifetime = stream.ConfigureAwait(false);
            var document = await XDocument.LoadAsync(stream, LoadOptions.None, cancellationToken).ConfigureAwait(false);
            var metadata = document.Root?.Elements().Single(element => element.Name.LocalName == "metadata");
            if (metadata is not null && string.Equals(metadata.Elements().Single(element => element.Name.LocalName == "id").Value, packageId, StringComparison.OrdinalIgnoreCase))
            {
                matches.Add((Path.GetFullPath(path), metadata.Elements().Single(element => element.Name.LocalName == "version").Value));
            }
        }

        return matches.Count == 1 ? matches[0] : throw new InvalidDataException($"Exactly one {packageId} candidate archive is required.");
    }

    private static async Task<byte[]> ReadEntryAsync(string archive, string name, CancellationToken cancellationToken)
    {
        var package = await ZipFile.OpenReadAsync(archive, cancellationToken).ConfigureAwait(false);
        await using var packageLifetime = package.ConfigureAwait(false);
        var entry = package.GetEntry(name) ?? throw new InvalidDataException($"The packed library asset '{name}' is missing.");
        var stream = await entry.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var streamLifetime = stream.ConfigureAwait(false);
        var buffer = new MemoryStream();
        await using var bufferLifetime = buffer.ConfigureAwait(false);
        await stream.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
        return buffer.ToArray();
    }

    internal static async Task<ProcessStartInfo> CreateCandidateRestoreAsync(
        string directory, string feed, string packages, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        var configPath = Path.Combine(directory, "NuGet.Config");
        var config = new XDocument(
            new XElement("configuration",
                new XElement("packageSources",
                    new XElement("clear"),
                    new XElement("add", new XAttribute("key", "candidate"), new XAttribute("value", feed)),
                    new XElement("add", new XAttribute("key", "nuget.org"), new XAttribute("value", "https://api.nuget.org/v3/index.json")))));
        await File.WriteAllTextAsync(configPath, config.ToString(), cancellationToken).ConfigureAwait(false);

        var info = ProcessRunner.Create("dotnet", directory, ["restore", .. arguments, "--configfile", configPath]);
        info.Environment["NUGET_PACKAGES"] = packages;
        return info;
    }

    private static async Task<string> ReadPackageVersionAsync(string packagesPropsPath, string packageId, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(packagesPropsPath);
        var document = await XDocument.LoadAsync(stream, LoadOptions.None, cancellationToken).ConfigureAwait(false);
        return document.Descendants("PackageVersion")
            .Single(element => string.Equals(element.Attribute("Include")?.Value, packageId, StringComparison.OrdinalIgnoreCase))
            .Attribute("Version")?.Value
            ?? throw new InvalidDataException($"Package '{packageId}' has no version in '{packagesPropsPath}'.");
    }

    private static async Task<(string TargetPath, string LanguageVersion)> BuildAsync(string root, string scratch, string output,
        string version, string aspireVersion, string sqsVersion, string framework, string feed, string candidateId, CancellationToken cancellationToken)
    {
        const string name = "candidate";
        var directory = Path.Combine(scratch, name);
        Directory.CreateDirectory(directory);
        foreach (var file in FixtureFiles)
        {
            File.Copy(Path.Combine(root, Fixture, file), Path.Combine(directory, file));
        }

        var packages = Path.Combine(scratch, name + "-packages");
        List<string> properties =
        [
            $"-p:Configuration={ToolApp.Configuration}", $"-p:TargetFramework={framework}", $"-p:ConsumerPackageVersion={version}",
            $"-p:AspireAppHostVersion={aspireVersion}", $"-p:AwsSdkSqsVersion={sqsVersion}", $"-p:ConsumerPackageId={candidateId}",
            "-p:ImportDirectoryBuildProps=false", "-p:ImportDirectoryBuildTargets=false",
        ];

        var restore = await CreateCandidateRestoreAsync(directory, feed, packages, properties, cancellationToken).ConfigureAwait(false);
        await ExecuteAsync(restore, "restore").ConfigureAwait(false);
        await ExecuteAsync(CreateBuildProcess(["build", "--no-restore", .. properties]), "build").ConfigureAwait(false);
        var evaluation = await ExecuteAsync(CreateBuildProcess(["msbuild", "-nologo", "-verbosity:quiet", "-getProperty:TargetPath,LangVersion", .. properties]),
            "output-path").ConfigureAwait(false);
        var evaluated = JsonNode.Parse(evaluation)?["Properties"];
        var target = evaluated?["TargetPath"]?.GetValue<string>();
        var language = evaluated?["LangVersion"]?.GetValue<string>();
        if (target is null || !Path.IsPathFullyQualified(target) || !File.Exists(target) || string.IsNullOrWhiteSpace(language))
        {
            throw new InvalidDataException($"Consumer {name} did not produce its evaluated target assembly or language version.");
        }

        return (target, language);

        ProcessStartInfo CreateBuildProcess(IEnumerable<string> arguments)
        {
            var info = ProcessRunner.Create("dotnet", directory, arguments);
            info.Environment["NUGET_PACKAGES"] = packages;
            return info;
        }

        async Task<string> ExecuteAsync(ProcessStartInfo info, string step)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(5));
            var result = await ProcessRunner.RunAsync(info, null, Path.Combine(output, name + "-" + step + ".log"), echo: true, timeout.Token).ConfigureAwait(false);
            return result.ExitCode == 0 ? result.Output : throw new InvalidOperationException($"Consumer {name}/{step} failed; native diagnostics were retained.");
        }
    }

    private static async Task RunCallerAsync(string targetPath, string hash, string emptyAws, string log, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        var info = CreateCallerProcess(Path.GetDirectoryName(targetPath)!, targetPath, hash, emptyAws);
        var result = await ProcessRunner.RunAsync(info, null, log, echo: true, timeout.Token).ConfigureAwait(false);
        if (result.ExitCode != 0
            || !result.Output.Contains("ROUNDTRIP_OK", StringComparison.Ordinal)
            || !result.Output.Contains("ABI_OK", StringComparison.Ordinal))
        {
            throw new InvalidDataException("The consumer did not complete the SDK round trip on the candidate graph.");
        }
    }

    private static ProcessStartInfo CreateCallerProcess(string workingDirectory, string targetPath, string hash, string emptyAws)
    {
        var info = ProcessRunner.Create("dotnet", workingDirectory, [targetPath, hash]);
        info.Environment["AWS_CONFIG_FILE"] = emptyAws;
        info.Environment["AWS_SHARED_CREDENTIALS_FILE"] = emptyAws;
        info.Environment["AWS_EC2_METADATA_DISABLED"] = "true";
        return info;
    }

}
