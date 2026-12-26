using System.Collections.Frozen;
using System.Collections.Immutable;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.LocalStack.Aws;

namespace Aspire.Hosting.LocalStack.LocalStack;

/// <summary>The required services, as LocalStack names them.</summary>
/// <param name="EagerLoadingNames">The names for the setting that starts them early.</param>
/// <param name="StatusKeys">The names on the health page.</param>
internal sealed record LocalStackServiceRequirements(ImmutableArray<string> EagerLoadingNames, ImmutableArray<string> StatusKeys)
{
    internal static LocalStackServiceRequirements Resolve(LocalStackResource resource)
    {
        if (resource.RequiredServices.IsEmpty)
        {
            return new LocalStackServiceRequirements([], []);
        }

        var (catalog, runtimeLabel) = SelectCatalog(resource);
        var missing = new List<AwsEmulatorService>();
        var eagerNames = ImmutableArray.CreateBuilder<string>();
        var statusKeys = ImmutableArray.CreateBuilder<string>();
        var seenEager = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenStatus = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var service in resource.RequiredServices.Distinct())
        {
            if (!catalog.TryGetValue(service, out var mapping))
            {
                missing.Add(service);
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

        return new LocalStackServiceRequirements(eagerNames.ToImmutable(), statusKeys.ToImmutable());
    }

    private static SelectedCatalog SelectCatalog(LocalStackResource resource)
    {
        if (resource.TryGetLastAnnotation<ContainerImageAnnotation>(out var image))
        {
            if (AwsServiceRequirements.Matches(image, LocalStackContainerImageTags.Image, LocalStackServiceCatalog.LegacyVersion))
            {
                return new SelectedCatalog(LocalStackServiceCatalog.Legacy, $"localstack-legacy {LocalStackServiceCatalog.LegacyVersion}");
            }

            if (AwsServiceRequirements.Matches(image, LocalStackContainerImageTags.Image, LocalStackServiceCatalog.CurrentImageTag))
            {
                return new SelectedCatalog(LocalStackServiceCatalog.Current, $"localstack-current {LocalStackServiceCatalog.CurrentImageTag}");
            }
        }

        resource.TryGetContainerImageName(useBuiltImage: false, out var effective);
        throw new DistributedApplicationException(
            $"LocalStack resource '{resource.Name}' cannot resolve explicit service requirements for unmatched image '{effective}'. " +
            $"Explicit service requirements match only qualified cataloged LocalStack images ({LocalStackContainerImageTags.Image}:{LocalStackServiceCatalog.CurrentImageTag} and {LocalStackContainerImageTags.Image}:{LocalStackServiceCatalog.LegacyVersion}).");
    }

    private sealed record SelectedCatalog(FrozenDictionary<AwsEmulatorService, LocalStackServiceMapping> Services, string Label);
}
