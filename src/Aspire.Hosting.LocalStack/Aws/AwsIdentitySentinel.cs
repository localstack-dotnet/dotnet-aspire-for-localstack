using System.Collections.Immutable;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.AWS.CloudFormation;
using Aspire.Hosting.LocalStack.Aws.Annotations;
using Aspire.Hosting.LocalStack.Aws.AutoWire;
using Microsoft.Extensions.Hosting;

namespace Aspire.Hosting.LocalStack.Aws;

/// <summary>
/// Decides when the workloads are inspected: each one as soon as it is in the model, and the mounts of all once more directly before the
/// orchestrator starts. <see cref="AwsWorkloadInspection"/> says what is rejected.
/// </summary>
internal sealed class AwsIdentitySentinel(Func<ImmutableArray<AwsWorkloadInspection.AppHostEndpoint>>? readAppHostEndpoints = null)
    : IHostedService
{
    private readonly AwsWorkloadInspection _inspection = new(readAppHostEndpoints);
    private Reconciliation? _reconciliation;
    private bool _hasHostProcesses;

    internal void WireAndInspectModel(DistributedApplicationModel model, AwsAutoWireContext autoWireContext)
    {
        _reconciliation = new(model, autoWireContext, [with(ReferenceEqualityComparer.Instance)]);
        ReconcileWorkloads();
    }

    internal void ReconcileWorkloads()
    {
        if (_reconciliation is not { } reconciliation)
        {
            return;
        }

        // Do not gather here: Aspire may cache the callback result before the list is complete.
        var added = reconciliation.Model.Resources.Where(reconciliation.SweptResources.Add).ToArray();
        RejectUnwiredStacks(added, reconciliation.AutoWireContext.Emulator);
        AwsAutoWireSweep.RunWorkloads(reconciliation.AutoWireContext, added);
        AwsWorkloadInspection.CheckMounts(added);
        foreach (var resource in added.OfType<IResourceWithEnvironment>().Where(resource => resource is not IAwsEmulatorBackend))
        {
            Attach(resource);
        }
    }

    private static void RejectUnwiredStacks(IEnumerable<IResource> resources, IAwsEmulatorBackend emulator)
    {
        if (resources.FirstOrDefault(resource => resource is ICloudFormationResource && !resource.HasAnnotationOfType<AwsAutoWiredAnnotation>())
            is { } stack)
        {
            throw new DistributedApplicationException(
                $"CloudFormation or CDK stack '{stack.Name}' was added after the AWS cloud emulator '{emulator.Name}' wired the AppHost model, " +
                "so Aspire.Hosting.AWS could provision it in the configured AWS account instead of the emulator. " +
                "Declare the stack before the AppHost is built.");
        }
    }

    internal void Attach(IResourceWithEnvironment resource)
    {
        if (!resource.HasAnnotationOfType<SentinelCallback>())
        {
            resource.Annotations.Add(new SentinelCallback(_inspection));
            _hasHostProcesses |= resource is ProjectResource or ExecutableResource;
        }
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        ReconcileWorkloads();

        if (_reconciliation is { } reconciliation)
        {
            // Later startup callbacks may also add a mount to a workload we have already seen.
            AwsWorkloadInspection.CheckMounts(reconciliation.Model.Resources);
        }

        if (_hasHostProcesses)
        {
            _inspection.CaptureInheritedEndpoints();
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private sealed record Reconciliation(DistributedApplicationModel Model, AwsAutoWireContext AutoWireContext,
        HashSet<IResource> SweptResources);

    /// <summary>The mark of a workload that is inspected already.</summary>
    private sealed class SentinelCallback(AwsWorkloadInspection inspection) : EnvironmentCallbackAnnotation(inspection.CheckEnvironment);
}
