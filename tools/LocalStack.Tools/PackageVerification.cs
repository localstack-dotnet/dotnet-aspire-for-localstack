using System.IO.Abstractions;
using System.IO.Compression;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace LocalStack.Tools;

internal sealed partial class PackageVerification(IFileSystem fileSystem)
{
    internal static readonly PackageContract Aws = new(
        "aws", "src/Aspire.Hosting.LocalStack/Aspire.Hosting.LocalStack.csproj",
        "Aspire.Hosting.LocalStack.dll", ["Aspire.Hosting", "Aspire.Hosting.AWS"], ["aspire", "localstack", "aws"], IsPreview: false);

    internal static readonly PackageContract Azure = new(
        "azure", "src/Aspire.Hosting.LocalStack.Azure/Aspire.Hosting.LocalStack.Azure.csproj",
        "Aspire.Hosting.LocalStack.Azure.dll", ["Aspire.Hosting", "Aspire.Hosting.Azure"], ["aspire", "localstack", "floci", "azure"], IsPreview: true);

    /// <summary>Every package that this repository publishes. The checks, the version and the publication read this list.</summary>
    internal static readonly PackageContract[] All = [Aws, Azure];

    private static readonly string[] RequiredAssets = ["README.md", "LICENSE", "THIRD-PARTY-NOTICES.md", "localstack-dotnet-square.png"];

    /// <summary>Opens a package. The archive closes the file, except when it cannot be created: for a broken file and for a stopped run.</summary>
    internal async Task<ZipArchive> OpenArchiveAsync(string archive, CancellationToken cancellationToken)
    {
        var file = fileSystem.File.OpenRead(archive);
        try
        {
            return await ZipArchive.CreateAsync(file, ZipArchiveMode.Read, leaveOpen: false, entryNameEncoding: null, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await file.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    internal async Task VerifyArchiveAsync(
        string archive, PackageContract contract, string packageId, string version, IReadOnlyList<string> frameworks, CancellationToken cancellationToken)
    {
        var package = await OpenArchiveAsync(archive, cancellationToken).ConfigureAwait(false);
        await using var packageLifetime = package.ConfigureAwait(false);
        var requiredEntries = frameworks.Select(framework => $"lib/{framework}/{contract.Library}").Concat(RequiredAssets);

        if (requiredEntries.FirstOrDefault(entry => package.GetEntry(entry) is null) is { } missingEntry)
        {
            throw new InvalidDataException($"The packed archive is missing '{missingEntry}'.");
        }

        var readme = await ReadTextAsync(package.GetEntry("README.md")!, cancellationToken).ConfigureAwait(false);

        if (LinkTarget().Matches(readme).Select(static link => link.Groups["target"].Value).FirstOrDefault(IsRelative) is { } relativeLink)
        {
            throw new InvalidDataException($"The packed README.md has the relative link '{relativeLink}'. nuget.org shows it without a target.");
        }

        var metadata = await ReadNuspecMetadataAsync(package, cancellationToken).ConfigureAwait(false);
        var actualId = ReadValue(metadata, "id");
        var actualVersion = ReadValue(metadata, "version");

        if (!string.Equals(actualId, packageId, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(actualVersion, version, StringComparison.Ordinal))
        {
            throw new InvalidDataException($"The packed nuspec identity '{actualId} {actualVersion}' does not match '{packageId} {version}'.");
        }

        var tags = ReadValue(metadata, "tags");

        if (contract.Tags.Except(tags.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal).FirstOrDefault() is { } missingTag)
        {
            throw new InvalidDataException($"The packed nuspec is missing the '{missingTag}' tag.");
        }

        // With its polyglot filter on, the Aspire CLI offers only packages with this tag to a TypeScript or Go AppHost. For a
        // local package source it splits the tags only at spaces.
        if (!tags.Split(' ').Contains("polyglot", StringComparer.Ordinal))
        {
            throw new InvalidDataException($"The packed nuspec must carry the 'polyglot' tag: '{tags}'.");
        }

        VerifyDependencies(metadata, contract.Dependencies, frameworks);
    }

    private static async Task<string> ReadTextAsync(ZipArchiveEntry entry, CancellationToken cancellationToken)
    {
        using var reader = new StreamReader(await entry.OpenAsync(cancellationToken).ConfigureAwait(false));
        return await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Whether a link is neither an address nor a heading of the same page.</summary>
    private static bool IsRelative(string target) => target is not ['#', ..] && !Uri.IsWellFormedUriString(target, UriKind.Absolute);

    [GeneratedRegex(@"\]\((?<target>[^)]*)\)", RegexOptions.NonBacktracking, matchTimeoutMilliseconds: Timeout.Infinite)]
    private static partial Regex LinkTarget();

    private static void VerifyDependencies(XElement metadata, IReadOnlyList<string> expected, IReadOnlyList<string> frameworks)
    {
        var groups = metadata.Elements().Where(static element => element.Name.LocalName == "dependencies").Elements().ToArray();
        var groupFrameworks = groups.Select(static group => group.Attribute("targetFramework")?.Value ?? "any").ToArray();

        if (!groupFrameworks.ToHashSet(StringComparer.Ordinal).SetEquals(frameworks))
        {
            throw new InvalidDataException(
                $"The packed nuspec must have dependency groups for exactly {string.Join(", ", frameworks)}, but it lists: {string.Join(", ", groupFrameworks)}.");
        }

        foreach (var framework in frameworks)
        {
            var actual = groups.SingleOrDefault(group => string.Equals(group.Attribute("targetFramework")?.Value, framework, StringComparison.Ordinal))?
                .Elements().Select(static dependency => dependency.Attribute("id")?.Value ?? string.Empty).ToArray() ?? [];

            if (!actual.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(expected))
            {
                throw new InvalidDataException(
                    $"The packed nuspec must depend on exactly {string.Join(", ", expected)} for {framework}, but it lists: {string.Join(", ", actual)}.");
            }
        }
    }

    internal static async Task<XElement> ReadNuspecMetadataAsync(ZipArchive package, CancellationToken cancellationToken)
    {
        var spec = package.Entries.Single(static entry => entry.FullName.EndsWith(".nuspec", StringComparison.Ordinal));
        var stream = await spec.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var streamLifetime = stream.ConfigureAwait(false);
        var document = await XDocument.LoadAsync(stream, LoadOptions.None, cancellationToken).ConfigureAwait(false);
        return document.Root?.Elements().SingleOrDefault(static element => element.Name.LocalName == "metadata")
            ?? throw new InvalidDataException("The packed nuspec is missing metadata.");
    }

    internal static string ReadValue(XElement metadata, string name) =>
        metadata.Elements().SingleOrDefault(element => element.Name.LocalName == name)?.Value ?? string.Empty;

    internal static async Task<ProjectMetadata> ReadProjectMetadataAsync(
        string project,
        CancellationToken cancellationToken)
    {
        var evaluation = await ToolApp.ReadProjectPropertyAsync(project, "PackageId,VersionPrefix,AspireVersion,TargetFrameworks", cancellationToken)
            .ConfigureAwait(false);
        var properties = JsonNode.Parse(evaluation)?["Properties"];
        var packageId = properties?["PackageId"]?.GetValue<string>();
        var versionPrefix = properties?["VersionPrefix"]?.GetValue<string>();
        var aspireVersion = properties?["AspireVersion"]?.GetValue<string>();
        var frameworks = properties?["TargetFrameworks"]?.GetValue<string>()
            ?.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        if (string.IsNullOrWhiteSpace(packageId) || string.IsNullOrWhiteSpace(versionPrefix)
            || string.IsNullOrWhiteSpace(aspireVersion) || frameworks is not { Length: > 0 })
        {
            throw new InvalidDataException($"Could not evaluate PackageId, VersionPrefix, AspireVersion, and TargetFrameworks for {project}.");
        }

        return new ProjectMetadata(packageId, versionPrefix, aspireVersion, frameworks);
    }

    /// <summary>Packs one package, or with <c>all</c> every one, for a publication.</summary>
    internal async Task<int> PackSelectedAsync(string root, string selection, string version, string output, CancellationToken cancellationToken)
    {
        var selected = Select(selection, version);
        var packages = new List<(string Project, ProjectMetadata Metadata)>();
        foreach (var project in selected.Select(package => Path.Combine(root, package.Project)))
        {
            var metadata = await ReadProjectMetadataAsync(project, cancellationToken).ConfigureAwait(false);
            RequireNumberOfSource(version, metadata);
            packages.Add((project, metadata));
        }

        var directory = ToolApp.NewOutput(fileSystem, output);
        foreach (var (project, metadata) in packages)
        {
            await PackAsync(root, project, directory, metadata.PackageId, version, directory, cancellationToken).ConfigureAwait(false);
        }

        return 0;
    }

    private static PackageContract[] Select(string selection, string version)
    {
        PackageContract[] selected = [.. All.Where(package => selection is "all" || package.Name == selection)];

        if (selected.Length == 0)
        {
            throw new ArgumentException($"Unknown package '{selection}'. Use all, {string.Join(" or ", All.Select(static package => package.Name))}.", nameof(selection));
        }

        var preview = selected.FirstOrDefault(static package => package.IsPreview);

        if (preview is not null && !version.Contains('-', StringComparison.Ordinal))
        {
            throw new ArgumentException($"The package '{preview.Name}' is a preview, so it needs a version of the form 1.2.3-label.1.", nameof(version));
        }

        return selected;
    }

    /// <summary>A package says the number that its commit says. Without this, a typing error or an old branch becomes a release that nobody can take back.</summary>
    private static void RequireNumberOfSource(string version, ProjectMetadata metadata)
    {
        if (version.Split('-', 2)[0] != metadata.VersionPrefix)
        {
            throw new ArgumentException($"The version '{version}' does not belong to this commit: the project of {metadata.PackageId} says {metadata.VersionPrefix}.", nameof(version));
        }
    }

    internal async Task<string> PackAsync(
        string root,
        string project,
        string feed,
        string packageId,
        string version,
        string output,
        CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        var info = ProcessRunner.Create("dotnet", root,
        [
            "pack", project, "--configuration", ToolApp.Configuration, "--output", feed, $"/p:Version={version}", "-nodeReuse:false",
        ]);
        var result = await ProcessRunner.RunAsync(info, null, Path.Combine(output, "pack.log"), echo: true, timeout.Token).ConfigureAwait(false);

        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException($"Packing {packageId}@{version} failed; see pack.log.");
        }

        var archive = Path.Combine(feed, $"{packageId}.{version}.nupkg");
        return fileSystem.File.Exists(archive) ? archive : throw new InvalidDataException($"Expected packed archive '{archive}' was not created.");
    }
}
