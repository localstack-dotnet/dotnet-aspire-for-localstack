using Amazon.CloudFormation.Model;
using Amazon.Runtime;

namespace Aspire.Hosting.LocalStack.Unit.Tests.Aws.Cdk;

/// <summary>Supplies SDK responses without constructing an SDK transport.</summary>
internal sealed class ScriptedCloudFormation
{
    internal ScriptedCloudFormation(string stackName, StackStatus? existing,
        ICollection<string> operations, Exception? createFailure = null)
    {
        var stack = existing;
        Client = Substitute.For<IAmazonCloudFormation>();
        var paginator = Substitute.For<IDescribeStacksPaginator>();
        var stacks = Substitute.For<IPaginatedEnumerable<Stack>>();
        Client.Paginators.DescribeStacks(Arg.Any<DescribeStacksRequest>()).Returns(paginator);
        paginator.Stacks.Returns(stacks);
        stacks.GetAsyncEnumerator(Arg.Any<CancellationToken>()).Returns(call => (stack is { } status
            ? new[] { ObservedStack(stackName, status) }.ToAsyncEnumerable()
            : AsyncEnumerable.Empty<Stack>()).GetAsyncEnumerator(call.Arg<CancellationToken>()));
        Client.CreateChangeSetAsync(Arg.Any<CreateChangeSetRequest>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            var request = call.Arg<CreateChangeSetRequest>();
            operations.Add($"{request.ChangeSetType}:{request.StackName}");
            return createFailure is null
                ? Task.FromResult(new CreateChangeSetResponse { Id = "arn:aws:cloudformation:us-east-1:000000000000:changeSet/test-change-set/test-id" })
                : Task.FromException<CreateChangeSetResponse>(createFailure);
        });
        Client.DeleteStackAsync(Arg.Any<DeleteStackRequest>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            operations.Add($"DELETE:{call.Arg<DeleteStackRequest>().StackName}");
            stack = null;
            return new DeleteStackResponse();
        });
        Client.DescribeChangeSetAsync(Arg.Any<DescribeChangeSetRequest>(), Arg.Any<CancellationToken>())
            .Returns(new DescribeChangeSetResponse { Status = ChangeSetStatus.CREATE_COMPLETE });
        Client.ExecuteChangeSetAsync(Arg.Any<ExecuteChangeSetRequest>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            operations.Add($"EXECUTE:{call.Arg<ExecuteChangeSetRequest>().StackName}");
            stack = StackStatus.CREATE_COMPLETE;
            return new ExecuteChangeSetResponse();
        });
        Client.DescribeStackEventsAsync(Arg.Any<DescribeStackEventsRequest>(), Arg.Any<CancellationToken>())
            .Returns(new DescribeStackEventsResponse { StackEvents = [] });
    }

    internal IAmazonCloudFormation Client { get; }

    private static Stack ObservedStack(string name, StackStatus status) => new()
    {
        StackName = name,
        StackId = $"arn:aws:cloudformation:us-east-1:000000000000:stack/{name}/test-id",
        StackStatus = status,
        Outputs = [new Output { OutputKey = "Marker", OutputValue = name }, new Output { OutputKey = "BootstrapVersion", OutputValue = "999" }],
    };
}
