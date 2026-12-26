using System.Collections.Immutable;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.LocalStack.Aws;

namespace Aspire.Hosting.LocalStack.Floci;

internal static class FlociServiceRequirements
{
    internal static ImmutableArray<string> ResolveExternalKeys(FlociAwsResource resource)
    {
        if (resource.RequiredServices.IsEmpty)
        {
            return [];
        }

        EnsureMatchedImage(resource);

        var missing = new List<AwsEmulatorService>();
        var hidden = new List<string>();
        var keys = ImmutableArray.CreateBuilder<string>();
        var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var service in resource.RequiredServices.Distinct())
        {
            if (!FlociServiceCatalog.ExternalKeys.TryGetValue(service, out var mappedKeys))
            {
                missing.Add(service);
                continue;
            }

            var hiddenKey = mappedKeys.FirstOrDefault(FlociServiceCatalog.HiddenStatusKeys.Contains);

            if (hiddenKey is not null)
            {
                hidden.Add($"{service} (key '{hiddenKey}')");
                continue;
            }

            foreach (var key in mappedKeys.Where(seenKeys.Add))
            {
                keys.Add(key);
            }
        }

        if (missing.Count > 0 || hidden.Count > 0)
        {
            var reasons = new List<string>();

            if (missing.Count > 0)
            {
                reasons.Add($"not listed by Floci {FlociServiceCatalog.VendorVersion}: {string.Join(", ", missing)}");
            }

            if (hidden.Count > 0)
            {
                reasons.Add($"hidden from Floci {FlociServiceCatalog.VendorVersion} status (/_floci/health): {string.Join(", ", hidden)}");
            }

            throw new DistributedApplicationException(
                $"Floci resource '{resource.Name}' cannot require explicit service(s) ({string.Join("; ", reasons)}). " +
                "Remove unobservable or unlisted services from WithEagerServices; ordinary AWS SDK calls remain unaffected.");
        }

        return keys.ToImmutable();
    }

    private static void EnsureMatchedImage(FlociAwsResource resource)
    {
        if (resource.TryGetLastAnnotation<ContainerImageAnnotation>(out var image)
            && AwsServiceRequirements.Matches(image, FlociAwsContainerImageTags.Image, FlociServiceCatalog.VendorVersion))
        {
            return;
        }

        resource.TryGetContainerImageName(useBuiltImage: false, out var effective);
        throw new DistributedApplicationException(
            $"Floci resource '{resource.Name}' cannot resolve explicit service requirements for unmatched image '{effective}'. " +
            $"Explicit service requirements match only cataloged Floci {FlociServiceCatalog.VendorVersion} ({FlociServiceCatalog.ImageReference}).");
    }
}
