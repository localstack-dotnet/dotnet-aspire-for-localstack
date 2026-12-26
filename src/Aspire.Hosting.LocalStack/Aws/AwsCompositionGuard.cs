using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.AWS.DynamoDB;
using Aspire.Hosting.LocalStack.Shared;

namespace Aspire.Hosting.LocalStack.Aws;

internal static class AwsCompositionGuard
{
    internal static IAwsEmulatorBackend? SingleEnabledEmulatorOrThrow(DistributedApplicationModel model)
    {
        var emulator = CloudEmulators.SingleEnabledOrThrow<IAwsEmulatorBackend>(model, "AWS", TypesKnownByName.FlociAwsContainerResource,
            static name => $"remove one of them, disable '{name}', or replace AddFlociAws(...) with AddFlociForAws(...) to use Floci with auto-wiring");

        if (emulator is null)
        {
            return null;
        }

        var dynamoDbLocals = model.Resources.OfType<IDynamoDBLocalResource>();

        if (dynamoDbLocals.Any())
        {
            throw new DistributedApplicationException(
                $"DynamoDB Local ({CloudEmulators.Names(dynamoDbLocals)}) cannot run with AWS cloud emulator '{emulator.Name}' ({emulator.BackendDisplayName}). " +
                "The LocalStack.Client connection style cannot send one service to a different endpoint. " +
                "Tables declared in CloudFormation or CDK exist only in the cloud emulator. " +
                "Disable the cloud emulator or remove DynamoDB Local.");
        }

        return emulator;
    }
}
