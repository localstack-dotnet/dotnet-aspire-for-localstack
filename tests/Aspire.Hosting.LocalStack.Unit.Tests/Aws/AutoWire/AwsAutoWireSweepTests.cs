using Aspire.Hosting.LocalStack.Aws.AutoWire;

namespace Aspire.Hosting.LocalStack.Unit.Tests.Aws.AutoWire;

public class AwsAutoWireSweepTests
{
    [Test]
    public async Task Pollers_Are_Tried_Before_CloudFormation()
    {
        await Assert.That(AwsAutoWireSweep.Rules.Select(rule => rule.GetType()))
            .IsEquivalentTo([typeof(EventSourcePollerAutoWireRule), typeof(CloudFormationAutoWireRule),
                    typeof(AwsLocalToolAutoWireRule), typeof(HostProcessAutoWireRule), typeof(SignalledContainerAutoWireRule)],
                TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    public async Task The_First_Rule_That_Applies_Wins()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = builder.AddLocalStack("localstack").WithLegacyRuntime();
        var worker = builder.AddExecutable("worker", "not-run", ".");
        await using var app = builder.Build();
        var first = new RecordingRule();
        var second = new RecordingRule();

        AwsAutoWireSweep.Run(new AwsAutoWireContext(builder, localStack.Resource, app.Services.GetRequiredService<AwsProfileEnvironment>()),
            app.Services.GetRequiredService<DistributedApplicationModel>(), [first, second]);

        await Assert.That(first.AutoWired).IsEquivalentTo(new IResource[] { worker.Resource });
        await Assert.That(second.AutoWired).IsEmpty();
    }

    /// <summary>Applies to every executable and records what it auto-wired.</summary>
    private sealed class RecordingRule : IAwsAutoWireRule
    {
        internal List<IResource> AutoWired { get; } = [];

        public bool Applies(IResource resource) => resource is ExecutableResource;

        public void AutoWire(IResource resource, AwsAutoWireContext context) => AutoWired.Add(resource);
    }
}
