using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.LocalStack.Aws.Annotations;

namespace Aspire.Hosting.LocalStack.Aws.AutoWire;

/// <summary>Auto-wires every AWS resource and every reachable workload in the model to the enabled AWS cloud emulator.</summary>
internal static class AwsAutoWireSweep
{
    private static readonly IAwsAutoWireRule[] ProvisioningRules = [new CloudFormationAutoWireRule()];

    /// <summary>The workload-phase rules in order: the first rule that applies to a resource wins.</summary>
    internal static IReadOnlyList<IAwsAutoWireRule> WorkloadRules { get; } =
    [
        new EventSourcePollerAutoWireRule(LambdaTestToolWarning.Default),
        new AwsLocalToolAutoWireRule(),
        new HostProcessAutoWireRule(),
        new SignalledContainerAutoWireRule(),
    ];

    internal static void RunProvisioning(AwsAutoWireContext context, DistributedApplicationModel model)
    {
        ApplyRules(context, [.. model.Resources], ProvisioningRules);
    }

    internal static void RunWorkloads(AwsAutoWireContext context, IEnumerable<IResource> resources) =>
        ApplyRules(context, [.. resources.Where(resource =>
            !string.Equals(resource.Name, AwsUpstreamTypes.AspireDashboardName, StringComparison.OrdinalIgnoreCase))], WorkloadRules);

    internal static void ApplyRules(AwsAutoWireContext context, IReadOnlyList<IResource> resources, IReadOnlyList<IAwsAutoWireRule> rules)
    {
        IReadOnlyCollection<IResource> modelResources = [.. context.Builder.Resources];
        foreach (var resource in resources)
        {
            if (resource is IAwsEmulatorBackend || resource.HasAnnotationOfType<AwsAutoWiredAnnotation>())
            {
                continue;
            }

            if (rules.FirstOrDefault(rule => rule.Applies(resource, modelResources)) is { } match)
            {
                resource.Annotations.Add(new AwsAutoWiredAnnotation(context.Emulator));
                match.AutoWire(resource, context);
            }
        }
    }
}
