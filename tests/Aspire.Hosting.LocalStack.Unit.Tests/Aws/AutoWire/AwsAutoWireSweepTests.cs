using Aspire.Hosting.LocalStack.Aws.AutoWire;
using TUnit.Assertions.Enums;

namespace Aspire.Hosting.LocalStack.Unit.Tests.Aws.AutoWire;

public sealed class AwsAutoWireSweepTests
{
    [Test]
    public async Task The_First_Rule_That_Applies_Wins()
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        var localStack = builder.AddLocalStack("localstack").WithLegacyRuntime();
        var worker = builder.AddExecutable("worker", "not-run", ".");
        await using var app = builder.Build();
        var first = new RecordingRule();
        var second = new RecordingRule();

        AwsAutoWireSweep.ApplyRules(new AwsAutoWireContext(builder, localStack.Resource, app.Services.GetRequiredService<AwsProfileEnvironment>()),
            [.. app.Services.GetRequiredService<DistributedApplicationModel>().Resources], [first, second]);

        await Assert.That(first.AutoWired).IsEquivalentTo(new IResource[] { worker.Resource }, CollectionOrdering.Matching);
        await Assert.That(second.AutoWired).IsEmpty();
    }

    /// <summary>Applies to every executable and records what it auto-wired.</summary>
    private sealed class RecordingRule : IAwsAutoWireRule
    {
        internal List<IResource> AutoWired { get; } = [];

        public bool TryAutoWire(IResource resource, AwsAutoWireContext context)
        {
            if (resource is not ExecutableResource)
            {
                return false;
            }

            AutoWired.Add(resource);
            return true;
        }
    }
}
