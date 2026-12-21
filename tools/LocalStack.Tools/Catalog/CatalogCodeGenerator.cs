using System.Collections.Immutable;
using System.Globalization;
using System.Text;

namespace LocalStack.Tools.Catalog;

internal static class CatalogCodeGenerator
{
    internal const string EnumRelativePath = "src/Aspire.Hosting.LocalStack/AwsEmulatorService.g.cs";
    internal const string LocalStackMapRelativePath = "src/Aspire.Hosting.LocalStack/LocalStack/LocalStackServiceCatalog.g.cs";
    internal const string FlociMapRelativePath = "src/Aspire.Hosting.LocalStack/Floci/FlociServiceCatalog.g.cs";

    internal static ImmutableArray<GeneratedCatalogFile> Generate(VerifiedCatalogInputs inputs) =>
    [
        new GeneratedCatalogFile(EnumRelativePath, GenerateEnum(inputs)),
        new GeneratedCatalogFile(LocalStackMapRelativePath, GenerateLocalStackMap(inputs)),
        new GeneratedCatalogFile(FlociMapRelativePath, GenerateFlociMap(inputs)),
    ];

    private static string GenerateEnum(VerifiedCatalogInputs inputs)
    {
        var summaryOverrides = inputs.Overrides.Entries
            .Where(static entry => entry.Summary is not null)
            .ToDictionary(static entry => entry.ServiceId, static entry => entry.Summary!, StringComparer.Ordinal);

        var sb = new StringBuilder(16_384);
        AppendHeader(sb, inputs.Lock);
        sb.Append("namespace Aspire.Hosting.LocalStack;\n\n");
        sb.Append("/// <summary>\n");
        sb.Append("/// Identifies an AWS service from the pinned AWS Service Ledger for explicit emulator readiness checks.\n");
        sb.Append("/// </summary>\n");
        sb.Append("public enum AwsEmulatorService\n");
        sb.Append("{\n");

        foreach (var service in inputs.Ledger.Services)
        {
            var summary = summaryOverrides.TryGetValue(service.ServiceId, out var overrideSummary)
                ? overrideSummary
                : CatalogValidator.DefaultEnumSummary(service.ServiceId);
            sb.Append("    /// <summary>");
            sb.Append(EscapeXml(summary));
            sb.Append("</summary>\n");
            sb.Append(CultureInfo.InvariantCulture, $"    {service.EnumName} = {service.Ordinal},\n");
        }

        sb.Append("}\n");
        return sb.ToString();
    }

    private static string GenerateLocalStackMap(VerifiedCatalogInputs inputs)
    {
        var currentVendor = inputs.Ledger.Vendors[CatalogValidator.LocalStackCurrentVendorId];
        var legacyVendor = inputs.Ledger.Vendors[CatalogValidator.LocalStackLegacyVendorId];

        var sb = new StringBuilder(16_384);
        AppendHeader(sb, inputs.Lock);
        sb.Append("using System.Collections.Frozen;\n");
        sb.Append("using System.Collections.Immutable;\n\n");
        sb.Append("namespace Aspire.Hosting.LocalStack.LocalStack;\n\n");
        sb.Append("internal readonly record struct LocalStackServiceMapping(\n");
        sb.Append("    ImmutableArray<string> EagerLoadingNames,\n");
        sb.Append("    ImmutableArray<string> StatusKeys);\n\n");
        sb.Append("internal static class LocalStackServiceCatalog\n");
        sb.Append("{\n");
        sb.Append(CultureInfo.InvariantCulture, $"    internal const string CurrentVersion = {Quote(currentVendor.Version)};\n");
        sb.Append(CultureInfo.InvariantCulture, $"    internal const string CurrentImageTag = {Quote(inputs.LocalStackCurrentBinding.ImageTag)};\n");
        sb.Append(CultureInfo.InvariantCulture, $"    internal const string LegacyVersion = {Quote(legacyVendor.Version)};\n\n");
        AppendLocalStackDictionary(sb, "Current", inputs.Ledger.Services, CatalogValidator.LocalStackCurrentVendorId);
        sb.Append('\n');
        AppendLocalStackDictionary(sb, "Legacy", inputs.Ledger.Services, CatalogValidator.LocalStackLegacyVendorId);
        sb.Append("}\n");
        return sb.ToString();
    }

    private static void AppendLocalStackDictionary(
        StringBuilder sb,
        string propertyName,
        ImmutableArray<LedgerService> services,
        string vendorId)
    {
        sb.Append(CultureInfo.InvariantCulture, $"    internal static FrozenDictionary<AwsEmulatorService, LocalStackServiceMapping> {propertyName} {{ get; }} =\n");
        sb.Append("        new Dictionary<AwsEmulatorService, LocalStackServiceMapping>\n");
        sb.Append("        {\n");

        foreach (var service in services)
        {
            if (!service.Listings.TryGetValue(vendorId, out var listing))
            {
                continue;
            }

            var keysLiteral = FormatImmutableArray(listing.Keys);
            sb.Append(CultureInfo.InvariantCulture,
                $"            [AwsEmulatorService.{service.EnumName}] = new({keysLiteral}, {keysLiteral}),\n");
        }

        sb.Append("        }.ToFrozenDictionary();\n");
    }

    private static string GenerateFlociMap(VerifiedCatalogInputs inputs)
    {
        var flociVendor = inputs.Ledger.Vendors[CatalogValidator.FlociVendorId];
        var hiddenKeys = inputs.FlociSnapshot.Entries
            .Where(static entry => !entry.IncludeInStatus)
            .Select(static entry => entry.Key)
            .OrderBy(static key => key, StringComparer.Ordinal)
            .ToArray();

        var sb = new StringBuilder(16_384);
        AppendHeader(sb, inputs.Lock);
        sb.Append("using System.Collections.Frozen;\n");
        sb.Append("using System.Collections.Immutable;\n\n");
        sb.Append("namespace Aspire.Hosting.LocalStack.Floci;\n\n");
        sb.Append("internal static class FlociServiceCatalog\n");
        sb.Append("{\n");
        sb.Append(CultureInfo.InvariantCulture, $"    internal const string VendorVersion = {Quote(flociVendor.Version)};\n");
        sb.Append(CultureInfo.InvariantCulture, $"    internal const string ImageReference = {Quote(flociVendor.ImageReference ?? string.Empty)};\n\n");
        sb.Append("    internal static FrozenDictionary<AwsEmulatorService, ImmutableArray<string>> ExternalKeys { get; } =\n");
        sb.Append("        new Dictionary<AwsEmulatorService, ImmutableArray<string>>\n");
        sb.Append("        {\n");

        foreach (var service in inputs.Ledger.Services)
        {
            if (!service.Listings.TryGetValue(CatalogValidator.FlociVendorId, out var listing))
            {
                continue;
            }

            sb.Append(CultureInfo.InvariantCulture,
                $"            [AwsEmulatorService.{service.EnumName}] = {FormatImmutableArray(listing.Keys)},\n");
        }

        sb.Append("        }.ToFrozenDictionary();\n\n");
        sb.Append("    internal static FrozenSet<string> HiddenStatusKeys { get; } =\n");
        sb.Append("        new HashSet<string>(StringComparer.OrdinalIgnoreCase)\n");
        sb.Append("        {\n");

        foreach (var key in hiddenKeys)
        {
            sb.Append(CultureInfo.InvariantCulture, $"            {Quote(key)},\n");
        }

        sb.Append("        }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);\n");
        sb.Append("}\n");
        return sb.ToString();
    }

    private static void AppendHeader(StringBuilder sb, CatalogLock catalogLock)
    {
        sb.Append("// <auto-generated/>\n");
        sb.Append(CultureInfo.InvariantCulture, $"// Source: {catalogLock.Repository} {catalogLock.Tag} ({catalogLock.Commit})\n");
        sb.Append("#nullable enable\n\n");
    }

    private static string FormatImmutableArray(ImmutableArray<string> keys) =>
        $"[{string.Join(", ", keys.Select(Quote))}]";

    private static string Quote(string value) =>
        $"\"{value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal)}\"";

    private static string EscapeXml(string value) =>
        value
            .Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal);
}
