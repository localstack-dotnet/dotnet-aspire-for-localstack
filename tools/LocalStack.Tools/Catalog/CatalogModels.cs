using System.Collections.Immutable;

namespace LocalStack.Tools.Catalog;

internal sealed record CatalogLock(
    string Repository,
    string Tag,
    string Commit,
    string SchemaVersion,
    string LedgerSha256);

internal sealed record CatalogOverrideEntry(
    string ServiceId,
    string Reason,
    string? Summary);

internal sealed record CatalogOverrides(ImmutableArray<CatalogOverrideEntry> Entries);

internal sealed record LedgerVendor(
    string Id,
    string Product,
    string SourceKind,
    string Version,
    string? ImageReference);

internal sealed record LedgerListing(
    ImmutableArray<string> Keys,
    string Via,
    string? ConfigKey);

internal sealed record LedgerService(
    string ServiceId,
    string EnumName,
    int Ordinal,
    string CliName,
    string LifecycleState,
    ImmutableDictionary<string, LedgerListing> Listings);

internal sealed record LedgerDocument(
    string SchemaVersion,
    string SourcesLockSha256,
    ImmutableDictionary<string, LedgerVendor> Vendors,
    ImmutableArray<LedgerService> Services);

internal sealed record SourcesLockDocument(
    string LedgerRelease,
    string LocalStackCurrentRef,
    string FlociRef,
    string FlociSnapshotSha256);

internal sealed record LocalStackCurrentBinding(
    string ImageRegistry,
    string ImageName,
    string ImageTag,
    string CoverageRevision,
    string CaptureFile,
    string CaptureSha256,
    string CapturedAt);

internal sealed record FlociSnapshotEntry(
    string Key,
    string? ConfigKey,
    bool IncludeInStatus);

internal sealed record FlociSnapshotDocument(
    string Source,
    string Ref,
    string VendorVersion,
    ImmutableArray<FlociSnapshotEntry> Entries);

internal sealed record VerifiedCatalogInputs(
    CatalogLock Lock,
    LedgerDocument Ledger,
    SourcesLockDocument SourcesLock,
    FlociSnapshotDocument FlociSnapshot,
    LocalStackCurrentBinding LocalStackCurrentBinding,
    CatalogOverrides Overrides);

internal sealed record GeneratedCatalogFile(string RelativePath, string Content);
