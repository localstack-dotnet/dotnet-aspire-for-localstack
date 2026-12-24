using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Aspire.Hosting.LocalStack.LocalStack;

namespace LocalStack.Tools.Catalog;

internal static partial class CatalogValidator
{
    internal const string ExpectedRepository = "localstack-dotnet/aws-service-ledger";
    internal const int SupportedSchemaMajor = 1;
    internal const string FlociVendorId = "floci";
    internal const string LocalStackCurrentVendorId = "localstack-current";
    internal const string LocalStackLegacyVendorId = "localstack-legacy";

    private static readonly JsonDocumentOptions StrictJsonOptions = new()
    {
        AllowDuplicateProperties = false,
        AllowTrailingCommas = false,
        CommentHandling = JsonCommentHandling.Disallow,
    };

    private static readonly FrozenSet<string> AllowedLockProperties =
        FrozenSet.ToFrozenSet(["repository", "tag", "commit", "schemaVersion", "files"], StringComparer.Ordinal);

    private static readonly FrozenSet<string> AllowedLockFileKeys =
        FrozenSet.ToFrozenSet(["ledger.json"], StringComparer.Ordinal);

    private static readonly FrozenSet<string> AllowedOverrideRootProperties =
        FrozenSet.ToFrozenSet(["entries"], StringComparer.Ordinal);

    private static readonly FrozenSet<string> AllowedOverrideEntryProperties =
        FrozenSet.ToFrozenSet(["serviceId", "reason", "summary"], StringComparer.Ordinal);

    private static readonly FrozenSet<string> AllowedCurrentBindingProperties =
        FrozenSet.ToFrozenSet(
            ["imageRegistry", "imageName", "imageTag", "coverageRevision", "captureFile", "captureSha256", "capturedAt"],
            StringComparer.Ordinal);

    private static readonly FrozenSet<string> AllowedLifecycleStates =
        FrozenSet.ToFrozenSet(["active", "removedFromAwsSdk"], StringComparer.Ordinal);

    private static readonly FrozenSet<string> AllowedSourceKinds =
        FrozenSet.ToFrozenSet(["health-snapshot", "coverage-index", "registry-source"], StringComparer.Ordinal);

    private static readonly FrozenSet<string> AllowedListingVias =
        FrozenSet.ToFrozenSet(["rule", "alias"], StringComparer.Ordinal);

    internal static string ComputeSha256Hex(ReadOnlySpan<byte> bytes) =>
        Convert.ToHexStringLower(SHA256.HashData(bytes));

    internal static VerifiedCatalogInputs Validate(
        byte[] lockBytes,
        byte[] ledgerBytes,
        byte[] sourcesLockBytes,
        byte[] flociSnapshotBytes,
        byte[] currentBindingBytes,
        byte[] currentCaptureBytes,
        byte[]? overridesBytes)
    {
        var catalogLock = ParseLock(lockBytes);
        var actualLedgerHash = ComputeSha256Hex(ledgerBytes);
        if (!string.Equals(actualLedgerHash, catalogLock.LedgerSha256, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"Catalog ledger.json SHA-256 mismatch: expected '{catalogLock.LedgerSha256}', got '{actualLedgerHash}'.");
        }

        var ledger = ParseLedger(ledgerBytes);
        ValidateSchemaAlignment(catalogLock, ledger);

        var actualSourcesLockHash = ComputeSha256Hex(sourcesLockBytes);
        if (!string.Equals(actualSourcesLockHash, ledger.SourcesLockSha256, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"Catalog sources/sources.lock.json SHA-256 mismatch: expected '{ledger.SourcesLockSha256}', got '{actualSourcesLockHash}'.");
        }

        var sourcesLock = ParseSourcesLock(sourcesLockBytes);
        var expectedTag = $"v{sourcesLock.LedgerRelease}";
        if (!string.Equals(catalogLock.Tag, expectedTag, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"Catalog tag/commit mismatch: lock tag '{catalogLock.Tag}' does not match sources.lock.json ledgerRelease '{sourcesLock.LedgerRelease}'.");
        }

        var actualFlociHash = ComputeSha256Hex(flociSnapshotBytes);
        if (!string.Equals(actualFlociHash, sourcesLock.FlociSnapshotSha256, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"Floci snapshot SHA-256 mismatch: expected '{sourcesLock.FlociSnapshotSha256}', got '{actualFlociHash}'.");
        }

        var flociSnapshot = ParseFlociSnapshot(flociSnapshotBytes);
        ValidateFlociVisibilityConsistency(ledger, sourcesLock, flociSnapshot);

        var currentBinding = ParseLocalStackCurrentBinding(currentBindingBytes);
        ValidateLocalStackCurrentBinding(currentBinding, currentCaptureBytes, ledger, sourcesLock);

        var overrides = overridesBytes is null
            ? new CatalogOverrides([])
            : ParseAndValidateOverrides(overridesBytes, ledger);

        return new VerifiedCatalogInputs(catalogLock, ledger, sourcesLock, flociSnapshot, currentBinding, overrides);
    }

    internal static void ValidateIdentityContinuity(LedgerDocument previous, LedgerDocument candidate)
    {
        var candidateByServiceId = candidate.Services.ToDictionary(static s => s.ServiceId, StringComparer.Ordinal);
        var candidateByEnumName = candidate.Services.ToDictionary(static s => s.EnumName, StringComparer.Ordinal);
        var candidateByOrdinal = candidate.Services.ToDictionary(static s => s.Ordinal);

        foreach (var prior in previous.Services)
        {
            if (!candidateByServiceId.TryGetValue(prior.ServiceId, out var current))
            {
                throw new InvalidDataException(
                    $"Catalog identity continuity violation: previously pinned service '{prior.ServiceId}' ({prior.EnumName} = {prior.Ordinal}) was removed.");
            }

            if (!string.Equals(current.EnumName, prior.EnumName, StringComparison.Ordinal))
            {
                throw new InvalidDataException(
                    $"Catalog identity continuity violation: service '{prior.ServiceId}' renamed member '{prior.EnumName}' to '{current.EnumName}'.");
            }

            if (current.Ordinal != prior.Ordinal)
            {
                throw new InvalidDataException(
                    $"Catalog identity continuity violation: service '{prior.ServiceId}' ({prior.EnumName}) changed ordinal from {prior.Ordinal} to {current.Ordinal}.");
            }

            if (!string.Equals(candidateByEnumName[prior.EnumName].ServiceId, prior.ServiceId, StringComparison.Ordinal)
                || !string.Equals(candidateByOrdinal[prior.Ordinal].ServiceId, prior.ServiceId, StringComparison.Ordinal))
            {
                throw new InvalidDataException(
                    $"Catalog identity continuity violation: member '{prior.EnumName}' = {prior.Ordinal} no longer belongs to '{prior.ServiceId}'.");
            }
        }
    }

    internal static void ValidateCheckedInEnumContinuity(string checkedInEnumSource, LedgerDocument ledger)
    {
        var ledgerByOrdinal = ledger.Services.ToDictionary(static s => s.Ordinal);
        var ledgerByName = ledger.Services.ToDictionary(static s => s.EnumName, StringComparer.Ordinal);
        foreach (var groups in EnumMemberRegex().Matches(checkedInEnumSource).Select(static match => match.Groups))
        {
            var name = groups["name"].Value;
            var ordinal = int.Parse(groups["ordinal"].Value, CultureInfo.InvariantCulture);
            if (!ledgerByOrdinal.TryGetValue(ordinal, out var byOrdinal))
            {
                throw new InvalidDataException(
                    $"Catalog identity continuity violation: checked-in enum member '{name} = {ordinal}' is missing from ledger.json.");
            }

            if (!string.Equals(byOrdinal.EnumName, name, StringComparison.Ordinal))
            {
                throw new InvalidDataException(
                    $"Catalog identity continuity violation: checked-in enum member '{name} = {ordinal}' was renamed to '{byOrdinal.EnumName}' in ledger.json.");
            }

            if (!ledgerByName.TryGetValue(name, out var byName) || byName.Ordinal != ordinal)
            {
                throw new InvalidDataException(
                    $"Catalog identity continuity violation: checked-in enum member '{name}' changed ordinal from {ordinal} to {byName?.Ordinal}.");
            }
        }
    }

    internal static bool IsStableReleaseTag(string tag) => ReleaseTagRegex().IsMatch(tag);

    internal static bool IsValidCommitSha(string sha) => CommitShaRegex().IsMatch(sha);

    internal static bool IsValidSha256(string hash) => Sha256Regex().IsMatch(hash);

    internal static string DefaultEnumSummary(string serviceId) => $"AWS service '{serviceId}'.";

    internal static LedgerDocument ParseLedger(byte[] ledgerBytes)
    {
        using var document = ParseJson(ledgerBytes, "catalog/ledger.json");
        var root = RequireObject(document.RootElement, "catalog/ledger.json");
        var schemaVersion = RequireString(root, "schemaVersion", "catalog/ledger.json");
        var (major, _) = ParseSchemaVersion(schemaVersion, "catalog/ledger.json");
        if (major != SupportedSchemaMajor)
        {
            throw new InvalidDataException(
                $"Unsupported ledger schemaVersion '{schemaVersion}'; expected major version {SupportedSchemaMajor}.");
        }

        var sourcesLockSha256 = RequireString(root, "sourcesLockSha256", "catalog/ledger.json");
        if (!IsValidSha256(sourcesLockSha256))
        {
            throw new InvalidDataException($"Invalid sourcesLockSha256 '{sourcesLockSha256}' in catalog/ledger.json.");
        }

        var vendors = ParseVendors(RequireObjectProperty(root, "vendors", "catalog/ledger.json"));
        var services = ParseServices(RequireArrayProperty(root, "services", "catalog/ledger.json"));
        return new LedgerDocument(schemaVersion, sourcesLockSha256, vendors, services);
    }

    private static CatalogLock ParseLock(byte[] lockBytes)
    {
        using var document = ParseJson(lockBytes, "catalog/catalog.lock.json");
        var root = RequireObject(document.RootElement, "catalog/catalog.lock.json");
        RejectUnexpectedProperties(root, AllowedLockProperties, "catalog/catalog.lock.json");

        var repository = RequireString(root, "repository", "catalog/catalog.lock.json");
        if (!string.Equals(repository, ExpectedRepository, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"Unexpected catalog repository '{repository}'; expected '{ExpectedRepository}'.");
        }

        var tag = RequireString(root, "tag", "catalog/catalog.lock.json");
        if (!IsStableReleaseTag(tag))
        {
            throw new InvalidDataException($"Invalid catalog release tag '{tag}'; expected vMAJOR.MINOR.PATCH.");
        }

        var commit = RequireString(root, "commit", "catalog/catalog.lock.json");
        if (!IsValidCommitSha(commit))
        {
            throw new InvalidDataException($"Invalid catalog commit SHA '{commit}'; expected 40 lowercase hex characters.");
        }

        var schemaVersion = RequireString(root, "schemaVersion", "catalog/catalog.lock.json");
        var (major, _) = ParseSchemaVersion(schemaVersion, "catalog/catalog.lock.json");
        if (major != SupportedSchemaMajor)
        {
            throw new InvalidDataException(
                $"Unsupported catalog lock schemaVersion '{schemaVersion}'; expected major version {SupportedSchemaMajor}.");
        }

        var files = RequireObjectProperty(root, "files", "catalog/catalog.lock.json");
        RejectUnexpectedProperties(files, AllowedLockFileKeys, "catalog/catalog.lock.json.files");
        if (!files.TryGetProperty("ledger.json", out var ledgerHashElement) || ledgerHashElement.ValueKind != JsonValueKind.String)
        {
            throw new InvalidDataException("Missing checksum for 'ledger.json' in catalog/catalog.lock.json.");
        }

        var ledgerSha256 = ledgerHashElement.GetString() ?? string.Empty;
        if (!IsValidSha256(ledgerSha256))
        {
            throw new InvalidDataException("Missing or invalid SHA-256 checksum for 'ledger.json' in catalog/catalog.lock.json.");
        }

        return new CatalogLock(repository, tag, commit, schemaVersion, ledgerSha256);
    }

    private static void ValidateSchemaAlignment(CatalogLock catalogLock, LedgerDocument ledger)
    {
        if (!string.Equals(catalogLock.SchemaVersion, ledger.SchemaVersion, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"Schema version mismatch: catalog.lock.json declares '{catalogLock.SchemaVersion}' but ledger.json declares '{ledger.SchemaVersion}'.");
        }

        var tagMajor = int.Parse(catalogLock.Tag[1..catalogLock.Tag.IndexOf('.', StringComparison.Ordinal)], CultureInfo.InvariantCulture);
        if (tagMajor != SupportedSchemaMajor)
        {
            throw new InvalidDataException(
                $"Catalog tag '{catalogLock.Tag}' major version {tagMajor} does not match supported schema major {SupportedSchemaMajor}.");
        }
    }

    private static ImmutableDictionary<string, LedgerVendor> ParseVendors(JsonElement vendorsElement)
    {
        var builder = ImmutableDictionary.CreateBuilder<string, LedgerVendor>(StringComparer.Ordinal);
        foreach (var property in vendorsElement.EnumerateObject())
        {
            var id = property.Name;
            var obj = RequireObject(property.Value, $"vendors.{id}");
            var product = RequireString(obj, "product", $"vendors.{id}");
            var sourceKind = RequireString(obj, "sourceKind", $"vendors.{id}");
            if (!AllowedSourceKinds.Contains(sourceKind))
            {
                throw new InvalidDataException($"Unknown closed enum value sourceKind '{sourceKind}' for vendor '{id}'.");
            }

            var version = RequireString(obj, "version", $"vendors.{id}");
            var imageReference = TryGetOptionalString(obj, "imageReference", $"vendors.{id}");
            builder.Add(id, new LedgerVendor(id, product, sourceKind, version, imageReference));
        }

        var missingVendor = new[] { FlociVendorId, LocalStackCurrentVendorId, LocalStackLegacyVendorId }
            .FirstOrDefault(vendor => !builder.ContainsKey(vendor));
        if (missingVendor is not null)
        {
            throw new InvalidDataException($"Required vendor '{missingVendor}' is missing from ledger.json.");
        }

        return builder.ToImmutable();
    }

    private static ImmutableArray<LedgerService> ParseServices(JsonElement servicesElement)
    {
        var seenServiceIds = new HashSet<string>(StringComparer.Ordinal);
        var seenEnumNames = new HashSet<string>(StringComparer.Ordinal);
        var seenOrdinals = new HashSet<int>();
        var list = ImmutableArray.CreateBuilder<LedgerService>();

        var index = 0;
        foreach (var item in servicesElement.EnumerateArray())
        {
            var context = $"services[{index}]";
            var obj = RequireObject(item, context);
            var serviceId = RequireString(obj, "serviceId", context);
            var enumObj = RequireObjectProperty(obj, "enum", context);
            var enumName = RequireString(enumObj, "name", $"{context}.enum");
            if (!EnumIdentifierRegex().IsMatch(enumName))
            {
                throw new InvalidDataException($"Invalid enum identifier '{enumName}' at {context}.");
            }

            if (!enumObj.TryGetProperty("ordinal", out var ordinalElement) || !ordinalElement.TryGetInt32(out var ordinal) || ordinal < 0)
            {
                throw new InvalidDataException($"Invalid ordinal for '{serviceId}' at {context}.");
            }

            if (!seenServiceIds.Add(serviceId))
            {
                throw new InvalidDataException($"Duplicate serviceId '{serviceId}' in ledger.json.");
            }

            if (!seenEnumNames.Add(enumName))
            {
                throw new InvalidDataException($"Duplicate enum name '{enumName}' in ledger.json.");
            }

            if (!seenOrdinals.Add(ordinal))
            {
                throw new InvalidDataException($"Duplicate enum ordinal {ordinal} in ledger.json.");
            }

            var cliName = RequireString(obj, "cliName", context);
            var lifecycleObj = RequireObjectProperty(obj, "lifecycle", context);
            var lifecycleState = RequireString(lifecycleObj, "state", $"{context}.lifecycle");
            if (!AllowedLifecycleStates.Contains(lifecycleState))
            {
                throw new InvalidDataException($"Unknown closed enum value lifecycle.state '{lifecycleState}' for '{serviceId}'.");
            }

            var listings = ParseListings(RequireObjectProperty(obj, "listings", context), $"{context}.listings");
            list.Add(new LedgerService(serviceId, enumName, ordinal, cliName, lifecycleState, listings));
            index++;
        }

        if (list.Count == 0)
        {
            throw new InvalidDataException("ledger.json contains no services.");
        }

        return [.. list.OrderBy(static s => s.Ordinal)];
    }

    private static ImmutableDictionary<string, LedgerListing> ParseListings(JsonElement listingsElement, string context)
    {
        var builder = ImmutableDictionary.CreateBuilder<string, LedgerListing>(StringComparer.Ordinal);
        foreach (var property in listingsElement.EnumerateObject())
        {
            var vendorId = property.Name;
            var obj = RequireObject(property.Value, $"{context}.{vendorId}");
            var keysElement = RequireArrayProperty(obj, "keys", $"{context}.{vendorId}");
            var keys = ImmutableArray.CreateBuilder<string>();
            var seenKeys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var keyElement in keysElement.EnumerateArray())
            {
                if (keyElement.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(keyElement.GetString()))
                {
                    throw new InvalidDataException($"Invalid listing key in {context}.{vendorId}.");
                }

                var key = keyElement.GetString()!;
                if (!seenKeys.Add(key))
                {
                    throw new InvalidDataException($"Duplicate listing key '{key}' in {context}.{vendorId}.");
                }

                keys.Add(key);
            }

            if (keys.Count == 0)
            {
                throw new InvalidDataException($"Empty listing keys array in {context}.{vendorId}.");
            }

            var via = RequireString(obj, "via", $"{context}.{vendorId}");
            if (!AllowedListingVias.Contains(via))
            {
                throw new InvalidDataException($"Unknown closed enum value via '{via}' in {context}.{vendorId}.");
            }

            var configKey = TryGetOptionalString(obj, "configKey", $"{context}.{vendorId}");
            builder.Add(vendorId, new LedgerListing(keys.ToImmutable(), via, configKey));
        }

        return builder.ToImmutable();
    }

    private static SourcesLockDocument ParseSourcesLock(byte[] sourcesLockBytes)
    {
        using var document = ParseJson(sourcesLockBytes, "catalog/sources/sources.lock.json");
        var root = RequireObject(document.RootElement, "catalog/sources/sources.lock.json");
        var ledgerRelease = RequireString(root, "ledgerRelease", "catalog/sources/sources.lock.json");
        var sources = RequireObjectProperty(root, "sources", "catalog/sources/sources.lock.json");
        var localStackCurrent = RequireObjectProperty(sources, LocalStackCurrentVendorId, "catalog/sources/sources.lock.json.sources");
        var localStackCurrentRef = RequireString(localStackCurrent, "ref", "sources.localstack-current");
        var floci = RequireObjectProperty(sources, FlociVendorId, "catalog/sources/sources.lock.json.sources");
        var flociRef = RequireString(floci, "ref", "sources.floci");
        var flociSnapshotSha256 = RequireString(floci, "snapshotSha256", "sources.floci");
        if (!IsValidSha256(flociSnapshotSha256))
        {
            throw new InvalidDataException($"Invalid sources.floci.snapshotSha256 '{flociSnapshotSha256}'.");
        }

        return new SourcesLockDocument(ledgerRelease, localStackCurrentRef, flociRef, flociSnapshotSha256);
    }

    internal static LocalStackCurrentBinding ParseLocalStackCurrentBinding(byte[] bindingBytes)
    {
        const string context = "catalog/localstack-current.binding.json";
        using var document = ParseJson(bindingBytes, context);
        var root = RequireObject(document.RootElement, context);
        RejectUnexpectedProperties(root, AllowedCurrentBindingProperties, context);

        var imageRegistry = RequireString(root, "imageRegistry", context);
        var imageName = RequireString(root, "imageName", context);
        var imageTag = RequireString(root, "imageTag", context);
        var coverageRevision = RequireString(root, "coverageRevision", context);
        var captureFile = RequireString(root, "captureFile", context);
        var captureSha256 = RequireString(root, "captureSha256", context);
        var capturedAt = RequireString(root, "capturedAt", context);

        if (!IsValidSha256(captureSha256))
        {
            throw new InvalidDataException($"Invalid captureSha256 '{captureSha256}' in '{context}'.");
        }

        if (!CaptureDateRegex().IsMatch(capturedAt))
        {
            throw new InvalidDataException($"Invalid capturedAt '{capturedAt}' in '{context}'; expected YYYY-MM-DD.");
        }

        if (Path.IsPathRooted(captureFile) || captureFile.Contains("..", StringComparison.Ordinal) || captureFile.Contains('\\', StringComparison.Ordinal))
        {
            throw new InvalidDataException($"Invalid captureFile '{captureFile}' in '{context}'; expected a relative POSIX path under catalog/.");
        }

        return new LocalStackCurrentBinding(
            imageRegistry, imageName, imageTag, coverageRevision, captureFile, captureSha256, capturedAt);
    }

    private static void ValidateLocalStackCurrentBinding(
        LocalStackCurrentBinding binding,
        byte[] captureBytes,
        LedgerDocument ledger,
        SourcesLockDocument sourcesLock)
    {
        var pinnedImage = LocalStackRuntimeCatalog.Production.Current;
        var boundImage = new LocalStackRuntimeImage(binding.ImageRegistry, binding.ImageName, binding.ImageTag, Digest: null);
        if (boundImage != pinnedImage)
        {
            throw new InvalidDataException(
                $"LocalStack current binding image '{boundImage.Registry}/{boundImage.Image}:{boundImage.Tag}' does not match the pinned image '{pinnedImage.Registry}/{pinnedImage.Image}:{pinnedImage.Tag}'. Capture the pinned image and update the binding.");
        }

        var ledgerRevision = ledger.Vendors[LocalStackCurrentVendorId].Version;
        if (!string.Equals(binding.CoverageRevision, ledgerRevision, StringComparison.Ordinal)
            || !string.Equals(binding.CoverageRevision, sourcesLock.LocalStackCurrentRef, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"LocalStack current binding coverageRevision '{binding.CoverageRevision}' does not match vendored ledger '{ledgerRevision}' / sources.lock '{sourcesLock.LocalStackCurrentRef}'.");
        }

        var actualCaptureSha = ComputeSha256Hex(captureBytes);
        if (!string.Equals(actualCaptureSha, binding.CaptureSha256, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"LocalStack current capture '{binding.CaptureFile}' SHA-256 mismatch: expected '{binding.CaptureSha256}', got '{actualCaptureSha}'.");
        }

        var (actualKeys, capturedVersion) = ReadHealthCapture(captureBytes);
        if (!string.Equals(capturedVersion, binding.ImageTag, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"LocalStack current capture '{binding.CaptureFile}' reports version '{capturedVersion}', but the binding pins image tag '{binding.ImageTag}'. Capture the pinned image and update the binding.");
        }

        var coverage = ledger.Services
            .Where(static s => s.Listings.ContainsKey(LocalStackCurrentVendorId))
            .SelectMany(static s => s.Listings[LocalStackCurrentVendorId].Keys)
            .ToHashSet(StringComparer.Ordinal);
        var expected = new HashSet<string>(coverage, StringComparer.Ordinal)
        {
            // Matches aws-service-ledger HealthCheck.cs at 906cd0e: pinpoint is a known extra health key absent from the coverage index.
            "pinpoint",
        };

        var unexpected = actualKeys.Count(key => !expected.Contains(key));
        if (unexpected != 0)
        {
            throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture,
                $"{LocalStackCurrentVendorId} health drift: {unexpected} unexpected, 0 missing."));
        }

        if (!actualKeys.Overlaps(coverage))
        {
            throw new InvalidDataException($"{LocalStackCurrentVendorId} health capture must contain at least one coverage key.");
        }
    }

    private static (HashSet<string> Keys, string Version) ReadHealthCapture(byte[] response)
    {
        const string invalid = "Expected a health capture with a string version and a nonempty services object with unique keys and string states.";
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(response, new JsonDocumentOptions { AllowDuplicateProperties = false });
        }
        catch (JsonException error)
        {
            throw new InvalidDataException(invalid, error);
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("services", out var services)
                || services.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("version", out var version)
                || version.ValueKind != JsonValueKind.String
                || string.IsNullOrWhiteSpace(version.GetString()))
            {
                throw new InvalidDataException(invalid);
            }

            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in services.EnumerateObject())
            {
                if (string.IsNullOrWhiteSpace(property.Name)
                    || property.Value.ValueKind != JsonValueKind.String
                    || !keys.Add(property.Name))
                {
                    throw new InvalidDataException(invalid);
                }
            }

            return keys.Count > 0 ? (keys, version.GetString()!) : throw new InvalidDataException(invalid);
        }
    }

    private static FlociSnapshotDocument ParseFlociSnapshot(byte[] flociSnapshotBytes)
    {
        using var document = ParseJson(flociSnapshotBytes, "catalog/snapshots/floci.json");
        var root = RequireObject(document.RootElement, "catalog/snapshots/floci.json");
        var source = RequireString(root, "source", "catalog/snapshots/floci.json");
        if (!string.Equals(source, FlociVendorId, StringComparison.Ordinal))
        {
            throw new InvalidDataException($"Expected Floci snapshot source '{FlociVendorId}', got '{source}'.");
        }

        var @ref = RequireString(root, "ref", "catalog/snapshots/floci.json");
        var vendor = RequireObjectProperty(root, "vendor", "catalog/snapshots/floci.json");
        var vendorVersion = RequireString(vendor, "version", "catalog/snapshots/floci.json.vendor");
        var entriesElement = RequireArrayProperty(root, "entries", "catalog/snapshots/floci.json");
        var entries = ImmutableArray.CreateBuilder<FlociSnapshotEntry>();
        var seenKeys = new HashSet<string>(StringComparer.Ordinal);
        var index = 0;
        foreach (var entryElement in entriesElement.EnumerateArray())
        {
            var context = $"floci.entries[{index}]";
            var obj = RequireObject(entryElement, context);
            var key = RequireString(obj, "key", context);
            if (!seenKeys.Add(key))
            {
                throw new InvalidDataException($"Duplicate Floci snapshot key '{key}'.");
            }

            if (!obj.TryGetProperty("includeInStatus", out var includeElement)
                || includeElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                throw new InvalidDataException($"Missing boolean includeInStatus for Floci key '{key}'.");
            }

            var configKey = TryGetOptionalString(obj, "configKey", context);
            entries.Add(new FlociSnapshotEntry(key, configKey, includeElement.GetBoolean()));
            index++;
        }

        if (entries.Count == 0)
        {
            throw new InvalidDataException("Floci snapshot contains no entries.");
        }

        return new FlociSnapshotDocument(source, @ref, vendorVersion, entries.ToImmutable());
    }

    private static void ValidateFlociVisibilityConsistency(
        LedgerDocument ledger,
        SourcesLockDocument sourcesLock,
        FlociSnapshotDocument flociSnapshot)
    {
        var ledgerFlociVersion = ledger.Vendors[FlociVendorId].Version;
        if (!string.Equals(flociSnapshot.Ref, sourcesLock.FlociRef, StringComparison.Ordinal)
            || !string.Equals(flociSnapshot.VendorVersion, ledgerFlociVersion, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"Floci snapshot version mismatch: ledger expects '{ledgerFlociVersion}', sources.lock expects '{sourcesLock.FlociRef}', snapshot has ref '{flociSnapshot.Ref}' / vendor '{flociSnapshot.VendorVersion}'.");
        }

        var knownKeys = flociSnapshot.Entries.Select(static e => e.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var service in ledger.Services)
        {
            if (!service.Listings.TryGetValue(FlociVendorId, out var listing))
            {
                continue;
            }

            var unknownKey = listing.Keys.FirstOrDefault(key => !knownKeys.Contains(key));
            if (unknownKey is not null)
            {
                throw new InvalidDataException(
                    $"Floci snapshot mismatch: ledger service '{service.ServiceId}' references Floci key '{unknownKey}' which is absent from snapshots/floci.json.");
            }
        }
    }

    private static CatalogOverrides ParseAndValidateOverrides(byte[] overridesBytes, LedgerDocument ledger)
    {
        using var document = ParseJson(overridesBytes, "catalog/overrides.json");
        var root = RequireObject(document.RootElement, "catalog/overrides.json");
        RejectUnexpectedProperties(root, AllowedOverrideRootProperties, "catalog/overrides.json");

        var entriesElement = RequireArrayProperty(root, "entries", "catalog/overrides.json");
        var servicesById = ledger.Services.ToDictionary(static s => s.ServiceId, StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var entries = ImmutableArray.CreateBuilder<CatalogOverrideEntry>();
        var index = 0;
        foreach (var entryElement in entriesElement.EnumerateArray())
        {
            var context = $"catalog/overrides.json.entries[{index}]";
            var obj = RequireObject(entryElement, context);
            RejectUnexpectedProperties(obj, AllowedOverrideEntryProperties, context);

            var serviceId = RequireString(obj, "serviceId", context);
            var reason = RequireString(obj, "reason", context);
            var summary = TryGetOptionalString(obj, "summary", context);

            if (!seen.Add(serviceId))
            {
                throw new InvalidDataException($"Duplicate override for serviceId '{serviceId}'.");
            }

            if (!servicesById.ContainsKey(serviceId))
            {
                throw new InvalidDataException($"Stale override: serviceId '{serviceId}' does not exist in ledger.json.");
            }

            if (string.IsNullOrWhiteSpace(summary) || string.Equals(summary, DefaultEnumSummary(serviceId), StringComparison.Ordinal))
            {
                throw new InvalidDataException(
                    $"Stale override: entry for serviceId '{serviceId}' has no effective presentation change.");
            }

            entries.Add(new CatalogOverrideEntry(serviceId, reason, summary));
            index++;
        }

        return new CatalogOverrides(entries.ToImmutable());
    }

    private static JsonDocument ParseJson(byte[] bytes, string sourceName)
    {
        try
        {
            return JsonDocument.Parse(bytes, StrictJsonOptions);
        }
        catch (JsonException error)
        {
            throw new InvalidDataException($"Malformed JSON in '{sourceName}': {error.Message}", error);
        }
    }

    private static (int Major, int Minor) ParseSchemaVersion(string value, string sourceName)
    {
        var match = SchemaVersionRegex().Match(value);
        if (!match.Success)
        {
            throw new InvalidDataException($"Invalid schemaVersion '{value}' in '{sourceName}'.");
        }

        return (
            int.Parse(match.Groups["major"].Value, CultureInfo.InvariantCulture),
            int.Parse(match.Groups["minor"].Value, CultureInfo.InvariantCulture));
    }

    private static JsonElement RequireObject(JsonElement element, string context) =>
        element.ValueKind == JsonValueKind.Object
            ? element
            : throw new InvalidDataException($"Expected a JSON object at '{context}'.");

    private static JsonElement RequireObjectProperty(JsonElement obj, string name, string context) =>
        obj.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.Object
            ? prop
            : throw new InvalidDataException($"Missing object property '{name}' in '{context}'.");

    private static JsonElement RequireArrayProperty(JsonElement obj, string name, string context) =>
        obj.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.Array
            ? prop
            : throw new InvalidDataException($"Missing array property '{name}' in '{context}'.");

    private static string RequireString(JsonElement obj, string name, string context) =>
        obj.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(prop.GetString())
            ? prop.GetString()!
            : throw new InvalidDataException($"Missing or blank string property '{name}' in '{context}'.");

    private static string? TryGetOptionalString(JsonElement obj, string name, string context)
    {
        if (!obj.TryGetProperty(name, out var prop) || prop.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        return prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : throw new InvalidDataException($"Property '{name}' in '{context}' must be a string.");
    }

    private static void RejectUnexpectedProperties(JsonElement obj, FrozenSet<string> allowed, string context)
    {
        var unexpected = obj.EnumerateObject().Select(static property => property.Name)
            .FirstOrDefault(name => !allowed.Contains(name));
        if (unexpected is not null)
        {
            throw new InvalidDataException($"Unexpected field '{unexpected}' in '{context}'.");
        }
    }

    [GeneratedRegex(@"\A(?<major>0|[1-9][0-9]*)\.(?<minor>0|[1-9][0-9]*)\z", RegexOptions.ExplicitCapture | RegexOptions.NonBacktracking, matchTimeoutMilliseconds: Timeout.Infinite)]
    private static partial Regex SchemaVersionRegex();

    [GeneratedRegex(@"\Av(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\z", RegexOptions.ExplicitCapture | RegexOptions.NonBacktracking, matchTimeoutMilliseconds: Timeout.Infinite)]
    private static partial Regex ReleaseTagRegex();

    [GeneratedRegex(@"\A[0-9a-f]{40}\z", RegexOptions.NonBacktracking, matchTimeoutMilliseconds: Timeout.Infinite)]
    private static partial Regex CommitShaRegex();

    [GeneratedRegex(@"\A[0-9a-f]{64}\z", RegexOptions.NonBacktracking, matchTimeoutMilliseconds: Timeout.Infinite)]
    private static partial Regex Sha256Regex();

    [GeneratedRegex(@"\A[A-Z][A-Za-z0-9]*\z", RegexOptions.NonBacktracking, matchTimeoutMilliseconds: Timeout.Infinite)]
    private static partial Regex EnumIdentifierRegex();

    [GeneratedRegex(@"^\s*(?<name>[A-Z][A-Za-z0-9]*)\s*=\s*(?<ordinal>[0-9]+)\s*,?\s*$", RegexOptions.Multiline | RegexOptions.NonBacktracking, matchTimeoutMilliseconds: Timeout.Infinite)]
    private static partial Regex EnumMemberRegex();

    [GeneratedRegex(@"\A[0-9]{4}-[0-9]{2}-[0-9]{2}\z", RegexOptions.ExplicitCapture | RegexOptions.NonBacktracking, matchTimeoutMilliseconds: Timeout.Infinite)]
    private static partial Regex CaptureDateRegex();
}
