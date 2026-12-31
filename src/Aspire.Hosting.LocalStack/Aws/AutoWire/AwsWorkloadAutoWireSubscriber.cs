using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Eventing;
using Aspire.Hosting.Lifecycle;

namespace Aspire.Hosting.LocalStack.Aws.AutoWire;

/// <summary>Wires and inspects workloads added after the builder-phase sweep.</summary>
internal sealed class AwsWorkloadAutoWireSubscriber(AwsIdentitySentinel sentinel, AwsProfileCheck profileCheck) : IDistributedApplicationEventingSubscriber
{
    public Task SubscribeAsync(IDistributedApplicationEventing eventing, DistributedApplicationExecutionContext executionContext,
        CancellationToken cancellationToken)
    {
        // Aspire calls this before the first event, and a callback of the user can already prepare a program there.
        profileCheck.AnswerLocally();
        eventing.Subscribe<BeforeStartEvent>((_, _) =>
        {
            sentinel.ReconcileWorkloads();
            return Task.CompletedTask;
        });
        return Task.CompletedTask;
    }
}
