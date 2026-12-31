using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Aspire.Hosting.LocalStack.LocalStack;
using Aspire.Hosting.LocalStack.Shared;

namespace LocalStack.Tools.Catalog;

/// <summary>
/// Checks that the vendored catalog files belong together. The rules for the content of the ledger are the ones of its own repository:
/// the hash in the lock binds this copy to a release that passed them.
/// </summary>
internal static partial class CatalogValidator
{
    internal const string ExpectedRepository = "localstack-dotnet/aws-service-ledger";
    internal const string FlociVendorId = "floci";
    internal const string LocalStackCurrentVendorId = "localstack-current";
    internal const string LocalStackLegacyVendorId = "localstack-legacy";
    private const string SupportedSchema = "1.";

    /// <summary>For the two files that we write ourselves. A field that nobody reads is a mistake there.</summary>
    private static readonly JsonSerializerOptions OwnFile = new(JsonSerializerOptions.Strict)
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        NewLine = "\n",
    };

    /// <summary>For the files of the ledger. A minor version of its schema can add fields.</summary>
    private static readonly JsonSerializerOptions LedgerFile = new(OwnFile) { UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip };

    internal static string ComputeSha256Hex(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    internal static bool IsStableReleaseTag(string tag) => ReleaseTagRegex().IsMatch(tag);

    internal static bool IsValidCommitSha(string sha) => CommitShaRegex().IsMatch(sha);

    internal static bool IsValidSha256(string hash) => Sha256Regex().IsMatch(hash);

    internal static byte[] WriteLock(CatalogLock catalogLock) => [.. JsonSerializer.SerializeToUtf8Bytes(catalogLock, OwnFile), (byte)'\n'];

    internal static LocalStackCurrentBinding ParseLocalStackCurrentBinding(byte[] bindingBytes)
    {
        var binding = Read<LocalStackCurrentBinding>(bindingBytes, CatalogTool.CurrentBindingRelativePath, OwnFile);
        Require(!Path.IsPathRooted(binding.CaptureFile) && !binding.CaptureFile.Contains("..", StringComparison.Ordinal),
            $"Invalid captureFile '{binding.CaptureFile}' in '{CatalogTool.CurrentBindingRelativePath}'; expected a path under catalog/.");
        return binding;
    }

    internal static LedgerDocument ParseLedger(byte[] ledgerBytes)
    {
        var ledger = Read<LedgerDocument>(ledgerBytes, CatalogTool.LedgerRelativePath, LedgerFile);
        Require(ledger.SchemaVersion.StartsWith(SupportedSchema, StringComparison.Ordinal), $"Unsupported ledger schemaVersion '{ledger.SchemaVersion}'; expected {SupportedSchema}x.");
        return ledger with { Services = [.. ledger.Services.OrderBy(static service => service.Enum.Ordinal)] };
    }

    internal static VerifiedCatalogInputs Validate(
        byte[] lockBytes,
        byte[] ledgerBytes,
        byte[] sourcesLockBytes,
        byte[] flociSnapshotBytes,
        byte[] currentBindingBytes,
        byte[] currentCaptureBytes)
    {
        var catalogLock = Read<CatalogLock>(lockBytes, CatalogTool.LockRelativePath, OwnFile);
        Require(catalogLock.Repository is ExpectedRepository, $"Unexpected catalog repository '{catalogLock.Repository}'; expected '{ExpectedRepository}'.");
        Require(IsStableReleaseTag(catalogLock.Tag), $"Invalid catalog release tag '{catalogLock.Tag}'; expected vMAJOR.MINOR.PATCH.");
        Require(IsValidCommitSha(catalogLock.Commit), $"Invalid catalog commit SHA '{catalogLock.Commit}'; expected 40 lowercase hex characters.");

        RequireHash(ledgerBytes, catalogLock.Files.LedgerSha256, "ledger.json");
        var ledger = ParseLedger(ledgerBytes);
        Require(catalogLock.SchemaVersion == ledger.SchemaVersion,
            $"Schema version mismatch: catalog.lock.json declares '{catalogLock.SchemaVersion}' but ledger.json declares '{ledger.SchemaVersion}'.");

        RequireHash(sourcesLockBytes, ledger.SourcesLockSha256, "sources/sources.lock.json");
        var sourcesLock = Read<SourcesLockDocument>(sourcesLockBytes, CatalogTool.SourcesLockRelativePath, LedgerFile);
        Require(catalogLock.Tag == $"v{sourcesLock.LedgerRelease}",
            $"Catalog tag/commit mismatch: lock tag '{catalogLock.Tag}' does not match sources.lock.json ledgerRelease '{sourcesLock.LedgerRelease}'.");

        RequireHash(flociSnapshotBytes, sourcesLock.Sources.Floci.SnapshotSha256, "snapshots/floci.json");
        var flociSnapshot = Read<FlociSnapshotDocument>(flociSnapshotBytes, CatalogTool.FlociSnapshotRelativePath, LedgerFile);
        ValidateFlociSnapshot(ledger, sourcesLock.Sources.Floci, flociSnapshot);

        var currentBinding = ParseLocalStackCurrentBinding(currentBindingBytes);
        ValidateLocalStackCurrentBinding(currentBinding, currentCaptureBytes, ledger, sourcesLock.Sources.LocalStackCurrent);
        return new VerifiedCatalogInputs(catalogLock, ledger, flociSnapshot, currentBinding);
    }

    /// <summary>A published enum member keeps its name and its number.</summary>
    internal static void ValidateIdentityContinuity(LedgerDocument previous, LedgerDocument candidate)
    {
        var candidates = candidate.Services.ToDictionary(static service => service.ServiceId, static service => service.Enum, StringComparer.Ordinal);
        foreach (var (id, prior) in previous.Services.Select(static service => (service.ServiceId, service.Enum)))
        {
            Require(candidates.TryGetValue(id, out var current), $"Catalog identity continuity violation: previously pinned service '{id}' ({prior.Name} = {prior.Ordinal}) was removed.");
            Require(current == prior, $"Catalog identity continuity violation: service '{id}' changed its member from '{prior.Name} = {prior.Ordinal}' to '{current?.Name} = {current?.Ordinal}'.");
        }
    }

    private static void ValidateFlociSnapshot(LedgerDocument ledger, LedgerSource source, FlociSnapshotDocument snapshot)
    {
        var version = ledger.Vendors.Floci.Version;
        Require(snapshot.Ref == source.Ref && snapshot.Vendor.Version == version,
            $"Floci snapshot version mismatch: ledger expects '{version}', sources.lock expects '{source.Ref}', snapshot has ref '{snapshot.Ref}' / vendor '{snapshot.Vendor.Version}'.");

        var unknown = Keys(ledger, FlociVendorId).Except(snapshot.Entries.Select(static entry => entry.Key), StringComparer.Ordinal).FirstOrDefault();
        Require(unknown is null, $"Floci snapshot mismatch: ledger.json references Floci key '{unknown}' which is absent from snapshots/floci.json.");
    }

    private static void ValidateLocalStackCurrentBinding(LocalStackCurrentBinding binding, byte[] captureBytes, LedgerDocument ledger, LedgerSource source)
    {
        var pinned = LocalStackRuntimeCatalog.Production.Current;
        Require(new LocalStackRuntimeImage(binding.ImageRegistry, binding.ImageName, binding.ImageTag, Digest: null) == pinned,
            $"LocalStack current binding image '{binding.ImageRegistry}/{binding.ImageName}:{binding.ImageTag}' does not match the pinned image '{pinned.Registry}/{pinned.Image}:{pinned.Tag}'. Capture the pinned image and update the binding.");

        var revision = ledger.Vendors.LocalStackCurrent.Version;
        Require(binding.CoverageRevision == revision && binding.CoverageRevision == source.Ref,
            $"LocalStack current binding coverageRevision '{binding.CoverageRevision}' does not match vendored ledger '{revision}' / sources.lock '{source.Ref}'.");

        RequireHash(captureBytes, binding.CaptureSha256, binding.CaptureFile);
        var capture = Read<HealthCapture>(captureBytes, binding.CaptureFile, LedgerFile);
        Require(capture.Version == binding.ImageTag,
            $"LocalStack current capture '{binding.CaptureFile}' reports version '{capture.Version}', but the binding pins image tag '{binding.ImageTag}'. Capture the pinned image and update the binding.");

        // The image serves other clouds and apps too, and reports them beside AWS. The coverage index does not have pinpoint.
        var reported = capture.Services.Keys.Where(static key => key is not "pinpoint" && !key.StartsWith("Microsoft.", StringComparison.Ordinal)
            && !key.StartsWith("gcp-", StringComparison.Ordinal) && !key.EndsWith("-app-emulator", StringComparison.Ordinal)).ToArray();
        var unexpected = reported.Except(Keys(ledger, LocalStackCurrentVendorId), StringComparer.Ordinal).ToArray();
        Require(reported is not [] && unexpected is [],
            $"{LocalStackCurrentVendorId} health drift: {unexpected.Length} unexpected of {reported.Length} keys.");
    }

    private static IEnumerable<string> Keys(LedgerDocument ledger, string vendor) =>
        ledger.Services.SelectMany(service => service.Listings.TryGetValue(vendor, out var listing) ? listing.Keys : []);

    private static T Read<T>(byte[] bytes, string file, JsonSerializerOptions options)
    {
        try
        {
            return JsonSerializer.Deserialize<T>(bytes, options) ?? throw new InvalidDataException($"'{file}' is empty.");
        }
        catch (JsonException error)
        {
            throw new InvalidDataException($"Cannot read '{file}': {error.Message}", error);
        }
    }

    private static void RequireHash(byte[] bytes, string expected, string file)
    {
        var actual = ComputeSha256Hex(bytes);
        Require(actual == expected, $"Catalog {file} SHA-256 mismatch: expected '{expected}', got '{actual}'.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidDataException(message);
        }
    }

    [GeneratedRegex(@"\Av(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\z", RegexOptions.ExplicitCapture | RegexOptions.NonBacktracking, matchTimeoutMilliseconds: Timeout.Infinite)]
    private static partial Regex ReleaseTagRegex();

    [GeneratedRegex(@"\A[0-9a-f]{40}\z", RegexOptions.NonBacktracking, matchTimeoutMilliseconds: Timeout.Infinite)]
    private static partial Regex CommitShaRegex();

    [GeneratedRegex(@"\A[0-9a-f]{64}\z", RegexOptions.NonBacktracking, matchTimeoutMilliseconds: Timeout.Infinite)]
    private static partial Regex Sha256Regex();
}
