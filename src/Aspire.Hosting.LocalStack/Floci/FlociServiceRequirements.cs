using System.Collections.Immutable;
using Aspire.Hosting.ApplicationModel;

namespace Aspire.Hosting.LocalStack.Floci;

internal static class FlociServiceRequirements
{
    internal static void ValidateArguments(AwsEmulatorService[] services)
    {
        ArgumentNullException.ThrowIfNull(services);
        var invalidIndex = Array.FindIndex(services, static service => !Enum.IsDefined(service));
        if (invalidIndex >= 0)
        {
            var invalid = services[invalidIndex];
            throw new ArgumentOutOfRangeException(nameof(services), invalid, $"Unknown AWS emulator service value '{invalid}'.");
        }
    }

    internal static void ValidateBeforeStart(FlociAwsResource resource) =>
        _ = ResolveExternalKeys(resource);

    internal static ImmutableArray<string> ResolveExternalKeys(FlociAwsResource resource)
    {
        ArgumentNullException.ThrowIfNull(resource);
        if (resource.RequiredServices.IsEmpty)
        {
            return [];
        }

        EnsureMatchedImage(resource);

        var missing = new List<AwsEmulatorService>();
        var hidden = new List<string>();
        var keys = ImmutableArray.CreateBuilder<string>();
        var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var service in resource.RequiredServices)
        {
            if (!FlociServiceCatalog.ExternalKeys.TryGetValue(service, out var mappedKeys))
            {
                if (!missing.Contains(service))
                {
                    missing.Add(service);
                }

                continue;
            }

            var hiddenKey = mappedKeys.FirstOrDefault(FlociServiceCatalog.HiddenStatusKeys.Contains);
            if (hiddenKey is not null)
            {
                var entry = $"{service} (key '{hiddenKey}')";
                if (!hidden.Contains(entry, StringComparer.Ordinal))
                {
                    hidden.Add(entry);
                }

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
        if (!resource.TryGetLastAnnotation<ContainerImageAnnotation>(out var annotation))
        {
            throw new DistributedApplicationException(
                $"Floci resource '{resource.Name}' has no container image annotation to match against Floci {FlociServiceCatalog.VendorVersion}.");
        }

        var registryMatches = annotation.Registry is null
            || string.Equals(annotation.Registry, FlociAwsContainerImageTags.Registry, StringComparison.Ordinal)
            || (string.Equals(FlociAwsContainerImageTags.Registry, "docker.io", StringComparison.Ordinal)
                && string.Equals(annotation.Registry, "index.docker.io", StringComparison.Ordinal));

        var matches = registryMatches
            && string.Equals(annotation.Image, FlociAwsContainerImageTags.Image, StringComparison.Ordinal)
            && string.Equals(annotation.Tag, FlociServiceCatalog.VendorVersion, StringComparison.Ordinal)
            && annotation.SHA256 is null;

        if (!matches)
        {
            var effective = FormatImageReference(annotation);
            throw new DistributedApplicationException(
                $"Floci resource '{resource.Name}' cannot resolve explicit service requirements for unmatched image '{effective}'. " +
                $"Explicit service requirements match only cataloged Floci {FlociServiceCatalog.VendorVersion} ({FlociServiceCatalog.ImageReference}).");
        }
    }

    private static string FormatImageReference(ContainerImageAnnotation annotation)
    {
        var prefix = string.IsNullOrEmpty(annotation.Registry) ? annotation.Image : $"{annotation.Registry}/{annotation.Image}";
        if (!string.IsNullOrEmpty(annotation.SHA256))
        {
            return $"{prefix}@sha256:{annotation.SHA256}";
        }

        return string.IsNullOrEmpty(annotation.Tag) ? prefix : $"{prefix}:{annotation.Tag}";
    }
}
