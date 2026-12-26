using System.Collections.Immutable;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Azure;
using Aspire.Hosting.LocalStack.Azure.Bridge.Annotations;

namespace Aspire.Hosting.LocalStack.Azure.Bridge;

/// <summary>
/// Classifies resources in an Aspire application model for local Azure emulation.
/// </summary>
internal static class AzureModelClassifier
{
    /// <summary>
    /// Returns the Azure resources in <paramref name="model"/> that are eligible for local Azure emulation,
    /// preserving model declaration order.
    /// </summary>
    internal static ImmutableArray<IResource> GetEligibleResources(DistributedApplicationModel model) =>
        [.. model.Resources.Where(IsEligible)];

    /// <summary>
    /// Returns whether <paramref name="resource"/> is an Azure resource that would otherwise be provisioned
    /// against Azure rather than already running on the machine, in a container such as Azurite or as a program such as Foundry Local.
    /// </summary>
    internal static bool IsEligible(IResource resource)
    {
        // Aspire deploys none of these, also when the AppHost runs. An app would wait for the address forever.
        if (resource.IsExcludedFromPublish() || resource.IsContainer() || resource.IsEmulator())
        {
            return false;
        }

        return resource is IAzureResource || resource.HasAnnotationOfType<AzureBicepResourceAnnotation>();
    }

    internal static bool IsAdopted(IResource resource) => resource.HasAnnotationOfType<AzureAdoptedResourceAnnotation>();

    internal static IEnumerable<IResource> SelfAndParents(IResource resource)
    {
        var visited = new HashSet<IResource>(ReferenceEqualityComparer.Instance);
        for (var current = resource; current is not null && visited.Add(current); current = (current as IResourceWithParent)?.Parent)
        {
            yield return current;
        }
    }

    /// <summary>Whether a value of the model takes something from an adopted resource, directly or through other values.</summary>
    internal static bool ReferencesAdoptedResource(object value)
    {
        var visited = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var queue = new Queue<object>();
        queue.Enqueue(value);

        while (queue.Count > 0)
        {
            var current = queue.Dequeue();

            if (!visited.Add(current))
            {
                continue;
            }

            if (current is AzureBicepResource bicep && IsAdopted(bicep))
            {
                return true;
            }

            if (current is IResourceWithParent { Parent: { } parent })
            {
                queue.Enqueue(parent);
            }

            if (current is IValueWithReferences withReferences)
            {
                foreach (var reference in withReferences.References.Where(static r => r is not null))
                {
                    queue.Enqueue(reference);
                }
            }
        }

        return false;
    }
}
