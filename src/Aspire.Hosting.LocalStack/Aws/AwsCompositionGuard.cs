using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.AWS.DynamoDB;

namespace Aspire.Hosting.LocalStack.Aws;

internal static class AwsCompositionGuard
{
    internal static IAwsEmulatorBackend? SingleEnabledEmulatorOrThrow(DistributedApplicationModel model)
    {
        IAwsEmulatorBackend[] enabled = [.. model.Resources.OfType<IAwsEmulatorBackend>().Where(backend => backend.IsEnabled)];
        if (enabled.Length > 1)
        {
            var names = string.Join(", ", enabled.Select(backend => $"'{backend.Name}'"));
            throw new DistributedApplicationException($"Only one AWS cloud emulator may be enabled per AppHost. Found: {names}.");
        }

        if (enabled is not [var emulator])
        {
            return null;
        }

        var toolkitEmulators = model.Resources
            .Where(resource => CommunityToolkitTypes.IsOrDerivesFrom(resource, CommunityToolkitTypes.FlociAwsContainerResource))
            .ToArray();
        if (toolkitEmulators.Length > 0)
        {
            var names = string.Join(", ", toolkitEmulators.Select(resource => $"'{resource.Name}'"));
            throw new DistributedApplicationException(
                $"AWS cloud emulator '{emulator.Name}' ({emulator.BackendDisplayName}) cannot run with the CommunityToolkit Floci AWS emulator {names}. " +
                $"Use one AWS emulator per AppHost: remove one of them, or disable '{emulator.Name}'.");
        }

        var dynamoDbLocals = model.Resources.OfType<IDynamoDBLocalResource>();
        if (dynamoDbLocals.Any())
        {
            var names = string.Join(", ", dynamoDbLocals.Select(resource => $"'{resource.Name}'"));
            throw new DistributedApplicationException(
                $"DynamoDB Local ({names}) cannot run with AWS cloud emulator '{emulator.Name}' ({emulator.BackendDisplayName}). " +
                "The LocalStack.Client connection style cannot send one service to a different endpoint. " +
                "Tables declared in CloudFormation or CDK exist only in the cloud emulator. " +
                "Disable the cloud emulator or remove DynamoDB Local.");
        }

        return emulator;
    }
}
