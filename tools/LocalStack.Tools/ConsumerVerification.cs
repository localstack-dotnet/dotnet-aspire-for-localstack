using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace LocalStack.Tools;

internal static class ConsumerVerification
{
    private const string Library = "Aspire.Hosting.LocalStack.dll";
    private const string Fixture = "tests/compatibility/LocalStack.LegacyConsumer";
    private const string BaselineVersion = "13.4.0";
    private static readonly string[] FixtureFiles = ["LocalStack.LegacyConsumer.csproj", "Directory.Packages.props", "Program.cs"];

    internal static async Task<int> RunAsync(string root, string packages, string outputPath, CancellationToken cancellationToken)
    {
        var packageId = await ToolApp.ReadProjectPropertyAsync(Path.Combine(root, ToolApp.HostingProject), "PackageId", cancellationToken).ConfigureAwait(false);
        var (archive, version) = await FindPackageAsync(packages, packageId, cancellationToken).ConfigureAwait(false);
        var output = ToolApp.NewOutput(outputPath);
        var scratch = Directory.CreateTempSubdirectory("localstack-consumer-");
        try
        {
            var sdkFamily = await ResolveConsumerSdkAsync(root, scratch.FullName, output, cancellationToken).ConfigureAwait(false);
            var framework = await ResolveConsumerFrameworkAsync(root, sdkFamily, cancellationToken).ConfigureAwait(false);
            var feed = Path.Combine(scratch.FullName, "feed");
            Directory.CreateDirectory(feed);
            File.Copy(archive, Path.Combine(feed, Path.GetFileName(archive)));
            var (baseline, _) = await BuildAsync(root, scratch.FullName, output, "baseline", BaselineVersion, framework, null, null, cancellationToken).ConfigureAwait(false);
            var (candidate, language) = await BuildAsync(root, scratch.FullName, output, "candidate", version, framework, feed, packageId, cancellationToken).ConfigureAwait(false);
            var candidateDirectory = Path.GetDirectoryName(candidate)!;
            var caller = Path.GetFileName(candidate);
            var cached = Path.Combine(scratch.FullName, "candidate-packages", packageId.ToLowerInvariant(), version.ToLowerInvariant());
            var checksum = Path.Combine(cached, $"{packageId.ToLowerInvariant()}.{version.ToLowerInvariant()}.nupkg.sha512");
            var saved = await VerifyHashControlsAsync(archive, checksum, cancellationToken).ConfigureAwait(false);
            var bytes = await ReadEntryAsync(archive, $"lib/{framework}/{Library}", cancellationToken).ConfigureAwait(false);
            var expected = Convert.ToHexString(SHA256.HashData(bytes));
            if (Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(Path.Combine(candidateDirectory, Library), cancellationToken).ConfigureAwait(false))) != expected)
            {
                throw new InvalidDataException("The candidate output contains a different library assembly.");
            }

            await RunCallerAsync(candidate, expected, Path.Combine(output, "source-run.log"), cancellationToken).ConfigureAwait(false);
            var staging = Path.Combine(scratch.FullName, "old-binary-on-candidate");
            ProcessRunner.CopyDirectory(candidateDirectory, staging);
            var stagedCaller = Path.Combine(staging, caller);
            File.Copy(baseline, stagedCaller, overwrite: true);
            await RunCallerAsync(stagedCaller, expected, Path.Combine(output, "binary-run.log"), cancellationToken).ConfigureAwait(false);
            var missing = Path.Combine(staging, Library);
            var retained = missing + ".retained";
            File.Move(missing, retained);
            try
            {
                using var missingTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                missingTimeout.CancelAfter(TimeSpan.FromSeconds(30));
                var result = await ProcessRunner.RunAsync(ProcessRunner.Create("dotnet", staging, [stagedCaller, expected]), null,
                    Path.Combine(output, "missing-assembly-negative.log"), echo: true, missingTimeout.Token).ConfigureAwait(false);
                if (result.ExitCode == 0 || result.Output.Contains("ABI_OK", StringComparison.Ordinal))
                {
                    throw new InvalidDataException("The missing-candidate negative control unexpectedly passed.");
                }
            }
            finally
            {
                File.Move(retained, missing);
            }

            var evidence = new JsonObject
            {
                ["baseline_package"] = BaselineVersion,
                ["candidate_package"] = version,
                ["sdk_family"] = sdkFamily,
                ["target_framework"] = framework,
                ["language"] = "C#" + language,
                ["package_sha512_verified"] = true,
                ["source_consumer"] = "passed",
                ["retained_api_old_binary_candidate_graph"] = "passed",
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

    private static async Task<string> ResolveConsumerFrameworkAsync(string root, string sdkFamily, CancellationToken cancellationToken)
    {
        var targets = await ToolApp.ReadProjectPropertyAsync(Path.Combine(root, "Directory.Build.props"), "AllTargetFrameworks", cancellationToken).ConfigureAwait(false);
        var framework = "net" + sdkFamily;
        return targets.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Contains(framework, StringComparer.Ordinal)
            ? framework
            : throw new InvalidDataException($"The package does not target {framework}, the framework exercised by the consumer SDK.");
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

    private static async Task<(string TargetPath, string LanguageVersion)> BuildAsync(string root, string scratch, string output,
        string name, string version, string framework, string? feed, string? candidateId, CancellationToken cancellationToken)
    {
        var directory = Path.Combine(scratch, name);
        Directory.CreateDirectory(directory);
        foreach (var file in FixtureFiles)
        {
            File.Copy(Path.Combine(root, Fixture, file), Path.Combine(directory, file));
        }

        var sources = new XElement("packageSources", new XElement("clear"));
        if (feed is not null)
        {
            sources.Add(new XElement("add", new XAttribute("key", "candidate"), new XAttribute("value", feed)));
        }

        sources.Add(new XElement("add", new XAttribute("key", "nuget.org"), new XAttribute("value", "https://api.nuget.org/v3/index.json")));
        var configuration = Path.Combine(directory, "NuGet.Config");
        await File.WriteAllTextAsync(configuration, new XDocument(new XElement("configuration", sources)).ToString(), cancellationToken).ConfigureAwait(false);
        List<string> properties =
        [
            $"-p:Configuration={ToolApp.Configuration}", $"-p:TargetFramework={framework}", $"-p:ConsumerPackageVersion={version}",
            "-p:ImportDirectoryBuildProps=false", "-p:ImportDirectoryBuildTargets=false",
        ];
        if (feed is not null)
        {
            properties.Add($"-p:ConsumerPackageId={candidateId}");
            properties.Add("-p:DefineConstants=CANDIDATE_FLUENT");
        }

        await ExecuteAsync(["restore", "--configfile", configuration, .. properties], "restore").ConfigureAwait(false);
        await ExecuteAsync(["build", "--no-restore", .. properties], "build").ConfigureAwait(false);
        var evaluation = await ExecuteAsync(["msbuild", "-nologo", "-verbosity:quiet", "-getProperty:TargetPath,LangVersion", .. properties],
            "output-path").ConfigureAwait(false);
        var evaluated = JsonNode.Parse(evaluation)?["Properties"];
        var target = evaluated?["TargetPath"]?.GetValue<string>();
        var language = evaluated?["LangVersion"]?.GetValue<string>();
        if (target is null || !Path.IsPathFullyQualified(target) || !File.Exists(target) || string.IsNullOrWhiteSpace(language))
        {
            throw new InvalidDataException($"Consumer {name} did not produce its evaluated target assembly or language version.");
        }

        return (target, language);

        async Task<string> ExecuteAsync(IEnumerable<string> arguments, string step)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(5));
            var info = ProcessRunner.Create("dotnet", directory, arguments);
            info.Environment["NUGET_PACKAGES"] = Path.Combine(scratch, name + "-packages");
            var result = await ProcessRunner.RunAsync(info, null, Path.Combine(output, name + "-" + step + ".log"), echo: true, timeout.Token).ConfigureAwait(false);
            return result.ExitCode == 0 ? result.Output : throw new InvalidOperationException($"Consumer {name}/{step} failed; native diagnostics were retained.");
        }
    }

    private static async Task RunCallerAsync(string targetPath, string hash, string log, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        var info = ProcessRunner.Create("dotnet", Path.GetDirectoryName(targetPath)!, [targetPath, hash]);
        var result = await ProcessRunner.RunAsync(info, null, log, echo: true, timeout.Token).ConfigureAwait(false);
        if (result.ExitCode != 0 || !result.Output.Contains("ABI_OK", StringComparison.Ordinal))
        {
            throw new InvalidDataException("The source or old-binary consumer did not complete on the candidate graph.");
        }
    }

}
