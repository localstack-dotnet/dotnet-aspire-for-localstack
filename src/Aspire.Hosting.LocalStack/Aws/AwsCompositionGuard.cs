using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.AWS.DynamoDB;
using Aspire.Hosting.LocalStack.Shared;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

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
            .Where(resource => TypeNames.IsOrDerivesFrom(resource, TypesKnownByName.FlociAwsContainerResource))
            .ToArray();
        if (toolkitEmulators.Length > 0)
        {
            var names = string.Join(", ", toolkitEmulators.Select(resource => $"'{resource.Name}'"));
            throw new DistributedApplicationException(
                $"AWS cloud emulator '{emulator.Name}' ({emulator.BackendDisplayName}) cannot run with the CommunityToolkit Floci AWS emulator {names}. " +
                $"Use one AWS emulator per AppHost: remove one of them, disable '{emulator.Name}', " +
                "or replace AddFlociAws(...) with AddFlociForAws(...) to use Floci with auto-wiring.");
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

    internal static void RequireSequentialHostedStartup(IServiceProvider services, IAwsEmulatorBackend emulator)
    {
        // With concurrent startup, the Generic Host still starts Aspire's orchestrator after an earlier
        // hosted StartAsync fails, so the pre-orchestrator inspection could not stop DCP.
        if (!services.GetRequiredService<IOptions<HostOptions>>().Value.ServicesStartConcurrently)
        {
            return;
        }

        throw new DistributedApplicationException(
            $"AWS cloud emulator '{emulator.Name}' ({emulator.BackendDisplayName}) cannot run with concurrent hosted-service startup: " +
            "the AWS cloud emulator needs sequential hosted-service startup. " +
            $"Set {nameof(HostOptions)}.{nameof(HostOptions.ServicesStartConcurrently)} to false, " +
            $"or disable '{emulator.Name}' ({emulator.EnabledConfigurationKey}=false).");
    }
}
