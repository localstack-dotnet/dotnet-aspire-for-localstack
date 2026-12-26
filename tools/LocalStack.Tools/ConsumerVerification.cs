using System.Diagnostics;
using System.IO.Abstractions;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace LocalStack.Tools;

internal sealed class ConsumerVerification(IFileSystem fileSystem)
{
    private const string Fixture = "tests/compatibility/LocalStack.Consumer";
    private static readonly string Library = PackageVerification.Aws.Library;
    private readonly PackageVerification _packageVerification = new(fileSystem);

    /// <summary>Checks every package that lies in the directory, on the files that a publication would push.</summary>
    internal async Task<int> RunAsync(string root, string packages, string outputPath, CancellationToken cancellationToken)
    {
        var output = ToolApp.NewOutput(fileSystem, outputPath);
        var verified = 0;
        foreach (var package in PackageVerification.All)
        {
            var metadata = await PackageVerification.ReadProjectMetadataAsync(Path.Combine(root, package.Project), cancellationToken)
                .ConfigureAwait(false);

            var found = await FindPackageAsync(packages, metadata.PackageId, cancellationToken).ConfigureAwait(false);

            if (found is null)
            {
                continue;
            }

            await _packageVerification.VerifyArchiveAsync(found.Path, package, metadata.PackageId, found.Version, metadata.TargetFrameworks, cancellationToken).ConfigureAwait(false);
            var candidate = new Candidate(metadata.PackageId, found.Version, metadata.AspireVersion, metadata.TargetFrameworks, found.Path);
            await (package == PackageVerification.Aws
                ? VerifyRunningConsumerAsync(root, candidate, output, cancellationToken)
                : VerifyBuildingConsumerAsync(root, candidate, output, cancellationToken)).ConfigureAwait(false);
            verified++;
        }

        return verified > 0 ? 0 : throw new InvalidDataException($"'{packages}' holds no package of this repository.");
    }

    /// <summary>
    /// Builds an AppHost that knows only the packed files, on every target framework and with the newest installed SDK. Nothing else compiles C# against
    /// a package that has no fixture to run: <c>check-export</c> and <c>check-apphosts</c> use both packages without a C# compiler.
    /// </summary>
    private async Task VerifyBuildingConsumerAsync(string root, Candidate candidate, string output, CancellationToken cancellationToken)
    {
        var scratch = fileSystem.Directory.CreateTempSubdirectory("localstack-consumer-");
        try
        {
            var feed = CreateFeed(scratch.FullName, candidate.Archive);
            foreach (var framework in candidate.TargetFrameworks)
            {
                await BuildAsync(Path.Combine(root, $"tests/compatibility/{candidate.PackageId}.Consumer"), scratch.FullName, $"{candidate.PackageId}-{framework}",
                    output, candidate, framework, feed, [], cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            scratch.Delete(recursive: true);
        }
    }

    private async Task VerifyRunningConsumerAsync(string root, Candidate package, string output, CancellationToken cancellationToken)
    {
        var (packageId, version, _, targets, archive) = package;
        var sqsVersion = await ReadPackageVersionAsync(Path.Combine(root, "Directory.Packages.props"), "AWSSDK.SQS", cancellationToken).ConfigureAwait(false);
        var scratch = fileSystem.Directory.CreateTempSubdirectory("localstack-consumer-");
        try
        {
            var sdkFamily = await ResolveConsumerSdkAsync(root, scratch.FullName, output, cancellationToken).ConfigureAwait(false);
            var framework = ResolveConsumerFramework(targets, sdkFamily);
            var feed = CreateFeed(scratch.FullName, archive);
            var candidate = await BuildAsync(Path.Combine(root, Fixture), scratch.FullName, "candidate", output, package, framework, feed,
                [$"-p:AwsSdkSqsVersion={sqsVersion}"], cancellationToken).ConfigureAwait(false);
            var candidateDirectory = Path.GetDirectoryName(candidate)!;
            var caller = Path.GetFileName(candidate);
            var cached = Path.Combine(scratch.FullName, "candidate-packages", packageId.ToLowerInvariant(), version.ToLowerInvariant());
            var checksum = Path.Combine(cached, $"{packageId.ToLowerInvariant()}.{version.ToLowerInvariant()}.nupkg.sha512");
            await VerifyHashControlsAsync(archive, checksum, cancellationToken).ConfigureAwait(false);
            var bytes = await ReadEntryAsync(archive, $"lib/{framework}/{Library}", cancellationToken).ConfigureAwait(false);
            var expected = Convert.ToHexString(SHA256.HashData(bytes));
            var assetsPath = Path.Combine(scratch.FullName, "candidate", "obj", "project.assets.json");
            await VerifyResolvedAssembliesAsync(assetsPath, candidateDirectory, packageId, version, framework, expected, cancellationToken)
                .ConfigureAwait(false);

            var emptyAws = Path.Combine(scratch.FullName, "empty-aws");
            await fileSystem.File.WriteAllTextAsync(emptyAws, string.Empty, cancellationToken).ConfigureAwait(false);
            await RunCallerAsync(candidate, expected, emptyAws, Path.Combine(output, "source-run.log"), cancellationToken).ConfigureAwait(false);

            // The same caller must fail once the candidate library is gone, so the run above proves that assembly loaded.
            var staging = Path.Combine(scratch.FullName, "candidate-without-library");
            ProcessRunner.CopyDirectory(candidateDirectory, staging);
            var stagedCaller = Path.Combine(staging, caller);
            fileSystem.File.Delete(Path.Combine(staging, Library));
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

    internal async Task VerifyResolvedAssembliesAsync(
        string assetsPath, string outputDirectory, string packageId, string version, string framework,
        string expectedLibrarySha256, CancellationToken cancellationToken)
    {
        var assetsFile = await fileSystem.File.ReadAllTextAsync(assetsPath, cancellationToken).ConfigureAwait(false);
        var assets = JsonNode.Parse(assetsFile)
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

        var library = fileSystem.File.Exists(resolvedLibrary) ? await fileSystem.File.ReadAllBytesAsync(resolvedLibrary, cancellationToken).ConfigureAwait(false) : null;

        if (library is null || Convert.ToHexString(SHA256.HashData(library)) != expectedLibrarySha256)
        {
            throw new InvalidDataException("The candidate output contains a different library assembly.");
        }

        string[] requiredAssemblies = ["Aspire.Hosting.dll", "Aspire.Hosting.AWS.dll"];

        if (requiredAssemblies.FirstOrDefault(required => !fileSystem.File.Exists(Path.Combine(outputDirectory, required))) is { } missingDependency)
        {
            throw new InvalidDataException($"The candidate output is missing resolved dependency '{missingDependency}'.");
        }

        if (fileSystem.Directory.EnumerateFiles(outputDirectory, "LocalStack.Client*.dll").Any())
        {
            throw new InvalidDataException("The candidate output unexpectedly contains LocalStack.Client.");
        }
    }

    private async Task<string> ResolveConsumerSdkAsync(string root, string scratch, string output, CancellationToken cancellationToken)
    {
        fileSystem.File.Copy(Path.Combine(root, Fixture, "global.json"), Path.Combine(scratch, "global.json"));
        var sdk = await ProcessRunner.RunAsync(ProcessRunner.Create("dotnet", scratch, ["--version"]), null,
            Path.Combine(output, "sdk.log"), echo: true, cancellationToken).ConfigureAwait(false);
        return sdk.ExitCode == 0 && Version.TryParse(sdk.Output.Trim(), out var sdkVersion)
            ? sdkVersion.ToString(2)
            : throw new InvalidDataException("The SDK pinned by the external fixture could not be resolved. See sdk.log.");
    }

    internal async Task VerifyPackageHashAsync(string archive, string checksum, CancellationToken cancellationToken)
    {
        var package = await fileSystem.File.ReadAllBytesAsync(archive, cancellationToken).ConfigureAwait(false);
        var recorded = await fileSystem.File.ReadAllTextAsync(checksum, cancellationToken).ConfigureAwait(false);

        if (recorded.Trim() != Convert.ToBase64String(SHA512.HashData(package)))
        {
            throw new InvalidDataException("The restored candidate differs from the supplied package archive.");
        }
    }

    private async Task VerifyHashControlsAsync(string archive, string checksum, CancellationToken cancellationToken)
    {
        await VerifyPackageHashAsync(archive, checksum, cancellationToken).ConfigureAwait(false);
        var saved = await fileSystem.File.ReadAllTextAsync(checksum, cancellationToken).ConfigureAwait(false);
        try
        {
            await fileSystem.File.WriteAllTextAsync(checksum, "deliberately-invalid-checksum", cancellationToken).ConfigureAwait(false);
            try
            {
                await VerifyPackageHashAsync(archive, checksum, cancellationToken).ConfigureAwait(false);
            }
            catch (InvalidDataException)
            {
                return;
            }

            throw new InvalidDataException("The package-checksum negative control unexpectedly passed.");
        }
        finally
        {
            await fileSystem.File.WriteAllTextAsync(checksum, saved, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private string CreateFeed(string scratch, string archive)
    {
        var feed = fileSystem.Directory.CreateDirectory(Path.Combine(scratch, "feed")).FullName;
        fileSystem.File.Copy(archive, Path.Combine(feed, Path.GetFileName(archive)));
        return feed;
    }

    private async Task<PackedFile?> FindPackageAsync(string directory, string packageId, CancellationToken cancellationToken)
    {
        var matches = new List<PackedFile>();
        foreach (var path in fileSystem.Directory.EnumerateFiles(directory, "*.nupkg"))
        {
            var package = await ZipArchive.CreateAsync(fileSystem.File.OpenRead(path), ZipArchiveMode.Read, leaveOpen: false, entryNameEncoding: null, cancellationToken).ConfigureAwait(false);
            await using var packageLifetime = package.ConfigureAwait(false);
            var metadata = await PackageVerification.ReadNuspecMetadataAsync(package, cancellationToken).ConfigureAwait(false);

            if (string.Equals(PackageVerification.ReadValue(metadata, "id"), packageId, StringComparison.OrdinalIgnoreCase))
            {
                matches.Add(new PackedFile(Path.GetFullPath(path), PackageVerification.ReadValue(metadata, "version")));
            }
        }

        return matches.Count switch
        {
            0 => null,
            1 => matches[0],
            _ => throw new InvalidDataException($"Only one {packageId} candidate archive is allowed."),
        };
    }

    private async Task<byte[]> ReadEntryAsync(string archive, string name, CancellationToken cancellationToken)
    {
        var package = await ZipArchive.CreateAsync(fileSystem.File.OpenRead(archive), ZipArchiveMode.Read, leaveOpen: false, entryNameEncoding: null, cancellationToken).ConfigureAwait(false);
        await using var packageLifetime = package.ConfigureAwait(false);
        var entry = package.GetEntry(name) ?? throw new InvalidDataException($"The packed library asset '{name}' is missing.");
        var stream = await entry.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var streamLifetime = stream.ConfigureAwait(false);
        var buffer = new MemoryStream();
        await using var bufferLifetime = buffer.ConfigureAwait(false);
        await stream.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
        return buffer.ToArray();
    }

    internal async Task<ProcessStartInfo> CreateCandidateRestoreAsync(
        string directory, string feed, string packages, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        var configPath = await WriteCandidateSourcesAsync(directory, feed, cancellationToken).ConfigureAwait(false);
        var info = ProcessRunner.Create("dotnet", directory, ["restore", .. arguments, "--configfile", configPath]);
        info.Environment["NUGET_PACKAGES"] = packages;
        return info;
    }

    internal async Task<string> WriteCandidateSourcesAsync(string directory, string feed, CancellationToken cancellationToken)
    {
        var configPath = Path.Combine(directory, "NuGet.Config");
        var config = new XDocument(
            new XElement("configuration",
                new XElement("packageSources",
                    new XElement("clear"),
                    new XElement("add", new XAttribute("key", "candidate"), new XAttribute("value", feed)),
                    new XElement("add", new XAttribute("key", "nuget.org"), new XAttribute("value", "https://api.nuget.org/v3/index.json")))));
        await fileSystem.File.WriteAllTextAsync(configPath, config.ToString(), cancellationToken).ConfigureAwait(false);
        return configPath;
    }

    private async Task<string> ReadPackageVersionAsync(string packagesPropsPath, string packageId, CancellationToken cancellationToken)
    {
        var stream = fileSystem.File.OpenRead(packagesPropsPath);
        await using var streamLifetime = stream.ConfigureAwait(false);
        var document = await XDocument.LoadAsync(stream, LoadOptions.None, cancellationToken).ConfigureAwait(false);
        return document.Descendants("PackageVersion")
            .Single(element => string.Equals(element.Attribute("Include")?.Value, packageId, StringComparison.OrdinalIgnoreCase))
            .Attribute("Version")?.Value
            ?? throw new InvalidDataException($"Package '{packageId}' has no version in '{packagesPropsPath}'.");
    }

    private async Task<string> BuildAsync(string fixture, string scratch, string name, string output, Candidate candidate, string framework, string feed,
        string[] fixtureProperties, CancellationToken cancellationToken)
    {
        var directory = fileSystem.Directory.CreateDirectory(Path.Combine(scratch, name)).FullName;
        string[] files = [.. fileSystem.Directory.EnumerateFiles(fixture).Where(static file => Path.GetFileName(file) is not "global.json"), Path.Combine(fixture, "..", "Directory.Packages.props")];
        foreach (var file in files)
        {
            fileSystem.File.Copy(file, Path.Combine(directory, Path.GetFileName(file)));
        }

        var packages = Path.Combine(scratch, name + "-packages");
        List<string> properties =
        [
            $"-p:Configuration={ToolApp.Configuration}", $"-p:TargetFramework={framework}", $"-p:ConsumerPackageVersion={candidate.Version}",
            $"-p:AspireAppHostVersion={candidate.AspireVersion}", $"-p:ConsumerPackageId={candidate.PackageId}",
            "-p:ImportDirectoryBuildProps=false", "-p:ImportDirectoryBuildTargets=false", .. fixtureProperties,
        ];

        var restore = await CreateCandidateRestoreAsync(directory, feed, packages, properties, cancellationToken).ConfigureAwait(false);
        await ExecuteAsync(restore, "restore").ConfigureAwait(false);
        await ExecuteAsync(CreateBuildProcess(["build", "--no-restore", .. properties]), "build").ConfigureAwait(false);
        var evaluation = CreateBuildProcess(["msbuild", "-nologo", "-verbosity:quiet", "-getProperty:TargetPath", .. properties]);
        var evaluated = await ExecuteAsync(evaluation, "output-path").ConfigureAwait(false);
        var target = evaluated.Trim();
        return Path.IsPathFullyQualified(target) && fileSystem.File.Exists(target)
            ? target
            : throw new InvalidDataException($"Consumer {name} did not produce its evaluated target assembly.");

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

    /// <summary>The packed file under test, and what its consumer has to be built with.</summary>
    private sealed record Candidate(string PackageId, string Version, string AspireVersion, string[] TargetFrameworks, string Archive);

    private sealed record PackedFile(string Path, string Version);
}
