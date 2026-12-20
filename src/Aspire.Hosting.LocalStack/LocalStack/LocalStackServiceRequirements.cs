using System.Collections.Frozen;
using System.Collections.Immutable;
using Aspire.Hosting.ApplicationModel;

namespace Aspire.Hosting.LocalStack.LocalStack;

internal static class LocalStackServiceRequirements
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

    internal static void ValidateBeforeStart(LocalStackResource resource) =>
        _ = Resolve(resource);

    internal static (ImmutableArray<string> EagerLoadingNames, ImmutableArray<string> StatusKeys) Resolve(LocalStackResource resource)
    {
        ArgumentNullException.ThrowIfNull(resource);
        if (resource.RequiredServices.IsEmpty)
        {
            return ([], []);
        }

        var (catalog, runtimeLabel) = SelectCatalog(resource);
        var missing = new List<AwsEmulatorService>();
        var eagerNames = ImmutableArray.CreateBuilder<string>();
        var statusKeys = ImmutableArray.CreateBuilder<string>();
        var seenEager = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenStatus = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var service in resource.RequiredServices)
        {
            if (!catalog.TryGetValue(service, out var mapping))
            {
                if (!missing.Contains(service))
                {
                    missing.Add(service);
                }

                continue;
            }

            foreach (var name in mapping.EagerLoadingNames.Where(seenEager.Add))
            {
                eagerNames.Add(name);
            }

            foreach (var key in mapping.StatusKeys.Where(seenStatus.Add))
            {
                statusKeys.Add(key);
            }
        }

        if (missing.Count > 0)
        {
            throw new DistributedApplicationException(
                $"LocalStack resource '{resource.Name}' ({runtimeLabel}) does not list explicit service requirement(s): {string.Join(", ", missing)}. " +
                "Remove unsupported services from WithEagerServices or omit explicit service requirements to use default lazy health.");
        }

        return (eagerNames.ToImmutable(), statusKeys.ToImmutable());
    }

    private static (FrozenDictionary<AwsEmulatorService, LocalStackServiceMapping> Catalog, string Label) SelectCatalog(LocalStackResource resource)
    {
        if (!resource.TryGetLastAnnotation<ContainerImageAnnotation>(out var annotation))
        {
            throw new DistributedApplicationException(
                $"LocalStack resource '{resource.Name}' has no container image annotation to match against the service catalog.");
        }

        var catalog = LocalStackRuntimeCatalog.Production;
        if (MatchesOfficialImage(annotation, catalog.Legacy)
            && string.Equals(catalog.Legacy.Tag, LocalStackServiceCatalog.LegacyVersion, StringComparison.Ordinal))
        {
            return (LocalStackServiceCatalog.Legacy, $"localstack-legacy {LocalStackServiceCatalog.LegacyVersion}");
        }

        if (MatchesOfficialImage(annotation, catalog.Current)
            && string.Equals(catalog.Current.Tag, LocalStackServiceCatalog.CurrentImageTag, StringComparison.Ordinal))
        {
            return (LocalStackServiceCatalog.Current, $"localstack-current {LocalStackServiceCatalog.CurrentImageTag}");
        }

        var effective = FormatImageReference(annotation);
        throw new DistributedApplicationException(
            $"LocalStack resource '{resource.Name}' cannot resolve explicit service requirements for unmatched image '{effective}'. " +
            $"Explicit service requirements match only qualified cataloged LocalStack images ({catalog.Current.Image}:{LocalStackServiceCatalog.CurrentImageTag} and {catalog.Legacy.Image}:{LocalStackServiceCatalog.LegacyVersion}).");
    }

    private static bool MatchesOfficialImage(ContainerImageAnnotation annotation, LocalStackRuntimeImage expected)
    {
        var registryMatches = annotation.Registry is null
            || string.Equals(annotation.Registry, expected.Registry, StringComparison.Ordinal)
            || (string.Equals(expected.Registry, "docker.io", StringComparison.Ordinal)
                && string.Equals(annotation.Registry, "index.docker.io", StringComparison.Ordinal));

        return registryMatches
            && string.Equals(annotation.Image, expected.Image, StringComparison.Ordinal)
            && string.Equals(annotation.Tag, expected.Tag, StringComparison.Ordinal)
            && string.Equals(annotation.SHA256, expected.Digest, StringComparison.Ordinal);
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
