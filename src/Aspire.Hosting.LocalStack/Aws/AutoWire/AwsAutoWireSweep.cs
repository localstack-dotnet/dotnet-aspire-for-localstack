using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.LocalStack.Aws.Annotations;

namespace Aspire.Hosting.LocalStack.Aws.AutoWire;

/// <summary>Auto-wires every AWS resource and every reachable workload in the model to the enabled AWS cloud emulator.</summary>
internal static class AwsAutoWireSweep
{
    /// <summary>The rules in the order the sweep tries them: the first rule that applies to a resource wins.</summary>
    internal static IReadOnlyList<IAwsAutoWireRule> Rules { get; } =
    [
        new EventSourcePollerAutoWireRule(),
        new CloudFormationAutoWireRule(),
        new AwsLocalToolAutoWireRule(),
        new HostProcessAutoWireRule(),
        new SignalledContainerAutoWireRule(),
    ];

    internal static void Run(AwsAutoWireContext context, DistributedApplicationModel model) => Run(context, model, Rules);

    internal static void Run(AwsAutoWireContext context, DistributedApplicationModel model, IReadOnlyList<IAwsAutoWireRule> rules)
    {
        foreach (var resource in model.Resources.ToArray())
        {
            if (resource is IAwsEmulatorBackend || resource.HasAnnotationOfType<AwsAutoWiredAnnotation>())
            {
                continue;
            }

            if (rules.FirstOrDefault(rule => rule.Applies(resource)) is { } match)
            {
                resource.Annotations.Add(new AwsAutoWiredAnnotation(context.Emulator));
                match.AutoWire(resource, context);
            }
        }
    }
}
