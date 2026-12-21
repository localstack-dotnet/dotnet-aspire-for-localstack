using System.Collections.Frozen;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;

namespace LocalStack.Tools.Catalog;

internal static class CatalogTool
{
    internal const string LockRelativePath = "catalog/catalog.lock.json";
    internal const string LedgerRelativePath = "catalog/ledger.json";
    internal const string SourcesLockRelativePath = "catalog/sources/sources.lock.json";
    internal const string FlociSnapshotRelativePath = "catalog/snapshots/floci.json";
    internal const string CurrentBindingRelativePath = "catalog/localstack-current.binding.json";
    internal const string OverridesRelativePath = "catalog/overrides.json";

    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    private static readonly FrozenSet<string> TrustedDownloadHosts = FrozenSet.ToFrozenSet(
        [
            "api.github.com",
            "github.com",
            "raw.githubusercontent.com",
            "objects.githubusercontent.com",
            "release-assets.githubusercontent.com",
        ],
        StringComparer.OrdinalIgnoreCase);

    internal static async Task<int> CheckAsync(
        string root,
        CancellationToken cancellationToken,
        string? previousLedgerPath = null)
    {
        var lockBytes = await ReadRequiredBytesAsync(root, LockRelativePath, cancellationToken).ConfigureAwait(false);
        var ledgerBytes = await ReadRequiredBytesAsync(root, LedgerRelativePath, cancellationToken).ConfigureAwait(false);
        var sourcesLockBytes = await ReadRequiredBytesAsync(root, SourcesLockRelativePath, cancellationToken).ConfigureAwait(false);
        var flociSnapshotBytes = await ReadRequiredBytesAsync(root, FlociSnapshotRelativePath, cancellationToken).ConfigureAwait(false);
        var currentBindingBytes = await ReadRequiredBytesAsync(root, CurrentBindingRelativePath, cancellationToken).ConfigureAwait(false);
        var currentBinding = CatalogValidator.ParseLocalStackCurrentBinding(currentBindingBytes);
        var currentCaptureBytes = await ReadRequiredBytesAsync(root, "catalog/" + currentBinding.CaptureFile, cancellationToken).ConfigureAwait(false);
        var overridesBytes = await ReadOptionalBytesAsync(root, OverridesRelativePath, cancellationToken).ConfigureAwait(false);

        var verified = CatalogValidator.Validate(
            lockBytes,
            ledgerBytes,
            sourcesLockBytes,
            flociSnapshotBytes,
            currentBindingBytes,
            currentCaptureBytes,
            overridesBytes);

        if (previousLedgerPath is not null)
        {
            var previousBytes = await File.ReadAllBytesAsync(previousLedgerPath, cancellationToken).ConfigureAwait(false);
            var previousLedger = CatalogValidator.ParseLedger(previousBytes);
            CatalogValidator.ValidateIdentityContinuity(previousLedger, verified.Ledger);
        }

        var enumPath = Path.Combine(root, CatalogCodeGenerator.EnumRelativePath);
        if (File.Exists(enumPath))
        {
            var checkedInEnum = await File.ReadAllTextAsync(enumPath, cancellationToken).ConfigureAwait(false);
            CatalogValidator.ValidateCheckedInEnumContinuity(checkedInEnum, verified.Ledger);
        }

        var generated = CatalogCodeGenerator.Generate(verified);
        foreach (var file in generated)
        {
            var fullPath = Path.Combine(root, file.RelativePath);
            if (!File.Exists(fullPath))
            {
                throw new InvalidDataException($"Generated catalog file '{file.RelativePath}' is missing.");
            }

            var actualBytes = await File.ReadAllBytesAsync(fullPath, cancellationToken).ConfigureAwait(false);
            var expectedBytes = Utf8NoBom.GetBytes(file.Content);
            if (!actualBytes.AsSpan().SequenceEqual(expectedBytes))
            {
                throw new InvalidDataException(
                    $"Generated catalog file '{file.RelativePath}' differs from fresh offline generation.");
            }
        }

        return 0;
    }

    internal static async Task<int> UpdateAsync(
        string root,
        string tag,
        HttpClient httpClient,
        CancellationToken cancellationToken,
        string? expectedCommit = null)
    {
        if (!CatalogValidator.IsStableReleaseTag(tag))
        {
            throw new ArgumentException($"Invalid catalog release tag '{tag}'; expected vMAJOR.MINOR.PATCH.", nameof(tag));
        }

        if (expectedCommit is not null && !CatalogValidator.IsValidCommitSha(expectedCommit))
        {
            throw new ArgumentException($"Invalid expected commit SHA '{expectedCommit}'.", nameof(expectedCommit));
        }

        var commit = await ResolveTagToCommitAsync(httpClient, CatalogValidator.ExpectedRepository, tag, cancellationToken).ConfigureAwait(false);
        if (expectedCommit is not null && !string.Equals(commit, expectedCommit, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"Tag/commit mismatch: tag '{tag}' resolved to commit '{commit}', expected '{expectedCommit}'.");
        }

        var sumsUrl = await ResolveChecksumsAssetUrlAsync(httpClient, CatalogValidator.ExpectedRepository, tag, commit, cancellationToken).ConfigureAwait(false);
        var sumsBytes = await DownloadBytesAsync(httpClient, sumsUrl, cancellationToken).ConfigureAwait(false);
        var expectedLedgerSha = ParseLedgerChecksum(Utf8NoBom.GetString(sumsBytes));

        var rawBase = $"https://raw.githubusercontent.com/{CatalogValidator.ExpectedRepository}/{commit}/";
        var ledgerBytes = await DownloadBytesAsync(httpClient, new Uri(rawBase + "ledger.json"), cancellationToken).ConfigureAwait(false);
        var sourcesLockBytes = await DownloadBytesAsync(httpClient, new Uri(rawBase + "sources/sources.lock.json"), cancellationToken).ConfigureAwait(false);
        var flociSnapshotBytes = await DownloadBytesAsync(httpClient, new Uri(rawBase + "snapshots/floci.json"), cancellationToken).ConfigureAwait(false);

        var actualLedgerSha = CatalogValidator.ComputeSha256Hex(ledgerBytes);
        if (!string.Equals(actualLedgerSha, expectedLedgerSha, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"Downloaded ledger.json SHA-256 '{actualLedgerSha}' does not match release SHA256SUMS '{expectedLedgerSha}'.");
        }

        var candidateLedger = CatalogValidator.ParseLedger(ledgerBytes);
        var lockJson = SerializeLock(new CatalogLock(
            CatalogValidator.ExpectedRepository, tag, commit, candidateLedger.SchemaVersion, expectedLedgerSha));
        var lockBytes = Utf8NoBom.GetBytes(lockJson);
        var currentBindingBytes = await ReadRequiredBytesAsync(root, CurrentBindingRelativePath, cancellationToken).ConfigureAwait(false);
        var currentBinding = CatalogValidator.ParseLocalStackCurrentBinding(currentBindingBytes);
        var captureRelativePath = "catalog/" + currentBinding.CaptureFile;
        var currentCaptureBytes = await ReadRequiredBytesAsync(root, captureRelativePath, cancellationToken).ConfigureAwait(false);
        var overridesBytes = await ReadOptionalBytesAsync(root, OverridesRelativePath, cancellationToken).ConfigureAwait(false);

        var verified = CatalogValidator.Validate(
            lockBytes,
            ledgerBytes,
            sourcesLockBytes,
            flociSnapshotBytes,
            currentBindingBytes,
            currentCaptureBytes,
            overridesBytes);

        await ValidateContinuityAgainstExistingPinAsync(root, verified.Ledger, cancellationToken).ConfigureAwait(false);

        var generated = CatalogCodeGenerator.Generate(verified);
        await StageVerifyAndCommitAsync(
            root,
            lockBytes,
            ledgerBytes,
            sourcesLockBytes,
            flociSnapshotBytes,
            currentBindingBytes,
            captureRelativePath,
            currentCaptureBytes,
            overridesBytes,
            generated,
            cancellationToken).ConfigureAwait(false);

        return 0;
    }

    private static async Task ValidateContinuityAgainstExistingPinAsync(
        string root,
        LedgerDocument candidateLedger,
        CancellationToken cancellationToken)
    {
        var existingLedgerPath = Path.Combine(root, LedgerRelativePath);
        if (!File.Exists(existingLedgerPath))
        {
            return;
        }

        var existingLedgerBytes = await File.ReadAllBytesAsync(existingLedgerPath, cancellationToken).ConfigureAwait(false);
        var existingLedger = CatalogValidator.ParseLedger(existingLedgerBytes);
        CatalogValidator.ValidateIdentityContinuity(existingLedger, candidateLedger);
    }

    private static async Task StageVerifyAndCommitAsync(
        string root,
        byte[] lockBytes,
        byte[] ledgerBytes,
        byte[] sourcesLockBytes,
        byte[] flociSnapshotBytes,
        byte[] currentBindingBytes,
        string captureRelativePath,
        byte[] currentCaptureBytes,
        byte[]? overridesBytes,
        IReadOnlyList<GeneratedCatalogFile> generated,
        CancellationToken cancellationToken)
    {
        var staging = Directory.CreateTempSubdirectory("localstack-catalog-stage-");
        try
        {
            await WriteStagedFilesAsync(staging.FullName, lockBytes, ledgerBytes, sourcesLockBytes, flociSnapshotBytes, generated, cancellationToken)
                .ConfigureAwait(false);
            await WriteFileAsync(Path.Combine(staging.FullName, CurrentBindingRelativePath), currentBindingBytes, cancellationToken).ConfigureAwait(false);
            await WriteFileAsync(Path.Combine(staging.FullName, captureRelativePath), currentCaptureBytes, cancellationToken).ConfigureAwait(false);
            if (overridesBytes is not null)
            {
                await WriteFileAsync(Path.Combine(staging.FullName, OverridesRelativePath), overridesBytes, cancellationToken).ConfigureAwait(false);
            }

            await CheckAsync(staging.FullName, cancellationToken).ConfigureAwait(false);

            await WriteStagedFilesAsync(root, lockBytes, ledgerBytes, sourcesLockBytes, flociSnapshotBytes, generated, cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            staging.Delete(recursive: true);
        }
    }

    internal static void ConfigureDefaultHttpClient(HttpClient client)
    {
        client.Timeout = TimeSpan.FromSeconds(30);
        client.DefaultRequestHeaders.UserAgent.ParseAdd("LocalStack.Aspire.Hosting.Tools/17.0");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
    }

    private static async Task WriteStagedFilesAsync(
        string root,
        byte[] lockBytes,
        byte[] ledgerBytes,
        byte[] sourcesLockBytes,
        byte[] flociSnapshotBytes,
        IReadOnlyList<GeneratedCatalogFile> generated,
        CancellationToken cancellationToken)
    {
        await WriteFileAsync(Path.Combine(root, LockRelativePath), lockBytes, cancellationToken).ConfigureAwait(false);
        await WriteFileAsync(Path.Combine(root, LedgerRelativePath), ledgerBytes, cancellationToken).ConfigureAwait(false);
        await WriteFileAsync(Path.Combine(root, SourcesLockRelativePath), sourcesLockBytes, cancellationToken).ConfigureAwait(false);
        await WriteFileAsync(Path.Combine(root, FlociSnapshotRelativePath), flociSnapshotBytes, cancellationToken).ConfigureAwait(false);

        foreach (var file in generated)
        {
            await WriteFileAsync(Path.Combine(root, file.RelativePath), Utf8NoBom.GetBytes(file.Content), cancellationToken)
                .ConfigureAwait(false);
        }
    }

    private static async Task WriteFileAsync(string path, byte[] bytes, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllBytesAsync(path, bytes, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<string> ResolveTagToCommitAsync(
        HttpClient httpClient,
        string repository,
        string tag,
        CancellationToken cancellationToken)
    {
        var refUrl = new Uri($"https://api.github.com/repos/{repository}/git/ref/tags/{tag}");
        var refBytes = await DownloadBytesAsync(httpClient, refUrl, cancellationToken).ConfigureAwait(false);
        using var refDoc = JsonDocument.Parse(refBytes);
        var obj = refDoc.RootElement.GetProperty("object");
        var type = obj.GetProperty("type").GetString();
        var sha = obj.GetProperty("sha").GetString();

        for (var hops = 0; hops < 5 && string.Equals(type, "tag", StringComparison.Ordinal); hops++)
        {
            if (string.IsNullOrWhiteSpace(sha) || !CatalogValidator.IsValidCommitSha(sha))
            {
                throw new InvalidDataException($"Tag '{tag}' resolved to invalid tag object SHA '{sha}'.");
            }

            var tagUrl = new Uri($"https://api.github.com/repos/{repository}/git/tags/{sha}");
            var tagBytes = await DownloadBytesAsync(httpClient, tagUrl, cancellationToken).ConfigureAwait(false);
            using var tagDoc = JsonDocument.Parse(tagBytes);
            var target = tagDoc.RootElement.GetProperty("object");
            type = target.GetProperty("type").GetString();
            sha = target.GetProperty("sha").GetString();
        }

        if (!string.Equals(type, "commit", StringComparison.Ordinal) || sha is null || !CatalogValidator.IsValidCommitSha(sha))
        {
            throw new InvalidDataException($"Tag '{tag}' did not peel to a commit SHA (got type '{type}', sha '{sha}').");
        }

        return sha;
    }

    private static async Task<Uri> ResolveChecksumsAssetUrlAsync(
        HttpClient httpClient,
        string repository,
        string tag,
        string peeledCommit,
        CancellationToken cancellationToken)
    {
        var releaseUrl = new Uri($"https://api.github.com/repos/{repository}/releases/tags/{tag}");
        var releaseBytes = await DownloadBytesAsync(httpClient, releaseUrl, cancellationToken).ConfigureAwait(false);
        using var releaseDoc = JsonDocument.Parse(releaseBytes);
        var root = releaseDoc.RootElement;

        var releaseTag = root.TryGetProperty("tag_name", out var tagProp) ? tagProp.GetString() : null;
        if (!string.Equals(releaseTag, tag, StringComparison.Ordinal))
        {
            throw new InvalidDataException($"Release tag_name '{releaseTag}' does not match requested tag '{tag}'.");
        }

        if ((root.TryGetProperty("draft", out var draftProp) && draftProp.GetBoolean())
            || (root.TryGetProperty("prerelease", out var preProp) && preProp.GetBoolean()))
        {
            throw new InvalidDataException($"Release '{tag}' is a draft or prerelease and cannot be pinned.");
        }

        var targetCommitish = root.TryGetProperty("target_commitish", out var commitishProp) ? commitishProp.GetString() : null;
        if (targetCommitish is not null
            && CatalogValidator.IsValidCommitSha(targetCommitish)
            && !string.Equals(targetCommitish, peeledCommit, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"Tag/commit mismatch: release '{tag}' target_commitish '{targetCommitish}' disagrees with peeled commit '{peeledCommit}'.");
        }

        if (!root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException($"Release '{tag}' has no assets; SHA256SUMS checksum file is missing.");
        }

        foreach (var asset in assets.EnumerateArray())
        {
            var name = asset.TryGetProperty("name", out var nameProp) ? nameProp.GetString() : null;
            if (!string.Equals(name, "SHA256SUMS", StringComparison.Ordinal))
            {
                continue;
            }

            var downloadUrl = asset.TryGetProperty("browser_download_url", out var urlProp) ? urlProp.GetString() : null;
            if (Uri.TryCreate(downloadUrl, UriKind.Absolute, out var uri) && IsTrustedUri(uri))
            {
                return uri;
            }

            throw new InvalidDataException($"Release '{tag}' SHA256SUMS asset has an untrusted download URL.");
        }

        throw new InvalidDataException($"Release '{tag}' is missing the required SHA256SUMS checksum asset.");
    }

    internal static string ParseLedgerChecksum(string sha256SumsContent)
    {
        foreach (var rawLine in sha256SumsContent.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            var parts = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 2
                && string.Equals(parts[1].TrimStart('*'), "ledger.json", StringComparison.Ordinal)
                && CatalogValidator.IsValidSha256(parts[0]))
            {
                return parts[0];
            }
        }

        throw new InvalidDataException("Missing valid SHA-256 checksum for 'ledger.json' in release SHA256SUMS.");
    }

    private static async Task<byte[]> DownloadBytesAsync(HttpClient httpClient, Uri uri, CancellationToken cancellationToken)
    {
        var current = uri;
        for (var redirects = 0; redirects <= 3; redirects++)
        {
            if (!IsTrustedUri(current))
            {
                throw new InvalidDataException($"Refusing to fetch untrusted catalog URI host '{current.Host}'.");
            }

            using var response = await httpClient.GetAsync(current, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Found
                or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect
                && response.Headers.Location is { } location)
            {
                current = location.IsAbsoluteUri ? location : new Uri(current, location);
                continue;
            }

            if (!response.IsSuccessStatusCode)
            {
                throw new InvalidDataException(
                    $"Catalog fetch from '{current.Host}{current.AbsolutePath}' failed with HTTP {(int)response.StatusCode}.");
            }

            return await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        }

        throw new InvalidDataException($"Too many redirects while fetching '{uri.Host}{uri.AbsolutePath}'.");
    }

    private static bool IsTrustedUri(Uri uri) =>
        string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
        && TrustedDownloadHosts.Contains(uri.Host);

    private static string SerializeLock(CatalogLock catalogLock)
    {
        var sb = new StringBuilder();
        sb.Append("{\n");
        sb.Append(CultureInfo.InvariantCulture, $"  \"repository\": \"{catalogLock.Repository}\",\n");
        sb.Append(CultureInfo.InvariantCulture, $"  \"tag\": \"{catalogLock.Tag}\",\n");
        sb.Append(CultureInfo.InvariantCulture, $"  \"commit\": \"{catalogLock.Commit}\",\n");
        sb.Append(CultureInfo.InvariantCulture, $"  \"schemaVersion\": \"{catalogLock.SchemaVersion}\",\n");
        sb.Append("  \"files\": {\n");
        sb.Append(CultureInfo.InvariantCulture, $"    \"ledger.json\": \"{catalogLock.LedgerSha256}\"\n");
        sb.Append("  }\n");
        sb.Append("}\n");
        return sb.ToString();
    }

    private static async Task<byte[]> ReadRequiredBytesAsync(string root, string relativePath, CancellationToken cancellationToken)
    {
        var fullPath = Path.Combine(root, relativePath);
        if (!File.Exists(fullPath))
        {
            throw new InvalidDataException($"Required catalog file '{relativePath}' is missing.");
        }

        return await File.ReadAllBytesAsync(fullPath, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<byte[]?> ReadOptionalBytesAsync(string root, string relativePath, CancellationToken cancellationToken)
    {
        var fullPath = Path.Combine(root, relativePath);
        return File.Exists(fullPath)
            ? await File.ReadAllBytesAsync(fullPath, cancellationToken).ConfigureAwait(false)
            : null;
    }
}
