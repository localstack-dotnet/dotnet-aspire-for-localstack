using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace LocalStack.Tools.Catalog;

internal sealed record CatalogLock(string Repository, string Tag, string Commit, string SchemaVersion, CatalogLockFiles Files);

internal sealed record CatalogLockFiles([property: JsonPropertyName("ledger.json")] string LedgerSha256);

internal sealed record LedgerDocument(
    string SchemaVersion,
    string SourcesLockSha256,
    PinnedVersions<LedgerVendor> Vendors,
    ImmutableArray<LedgerService> Services);

/// <summary>The three vendor versions that we generate code for.</summary>
internal sealed record PinnedVersions<T>(
    T Floci,
    [property: JsonPropertyName(CatalogValidator.LocalStackCurrentVendorId)] T LocalStackCurrent,
    [property: JsonPropertyName(CatalogValidator.LocalStackLegacyVendorId)] T LocalStackLegacy);

internal sealed record LedgerVendor(string Version, string? ImageReference = null);

internal sealed record LedgerService(string ServiceId, LedgerMember Enum, ImmutableDictionary<string, LedgerListing> Listings);

internal sealed record LedgerMember(string Name, int Ordinal);

internal sealed record LedgerListing(ImmutableArray<string> Keys);

internal sealed record SourcesLockDocument(string LedgerRelease, PinnedVersions<LedgerSource> Sources);

internal sealed record LedgerSource(string Ref, string SnapshotSha256);

internal sealed record LocalStackCurrentBinding(
    string ImageRegistry,
    string ImageName,
    string ImageTag,
    string CoverageRevision,
    string CaptureFile,
    string CaptureSha256,
    DateOnly CapturedAt);

internal sealed record HealthCapture(ImmutableDictionary<string, string> Services, string Version);

internal sealed record FlociSnapshotDocument(string Ref, LedgerVendor Vendor, ImmutableArray<FlociSnapshotEntry> Entries);

internal sealed record FlociSnapshotEntry(string Key, bool IncludeInStatus);

internal sealed record VerifiedCatalogInputs(
    CatalogLock Lock,
    LedgerDocument Ledger,
    FlociSnapshotDocument FlociSnapshot,
    LocalStackCurrentBinding LocalStackCurrentBinding);

internal sealed record GeneratedCatalogFile(string RelativePath, string Content);
