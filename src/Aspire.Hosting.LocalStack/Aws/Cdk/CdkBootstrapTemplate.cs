using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.AWS;
using Aspire.Hosting.AWS.CDK;
using Aspire.Hosting.AWS.CloudFormation;
using Aspire.Hosting.LocalStack.Aws.CloudFormation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Aspire.Hosting.LocalStack.Aws.Cdk;

internal static partial class CdkBootstrapTemplate
{
    private const string Name = "CDKBootstrap";
    private const string AwsFailureState = "Failed to Provision";

    internal static void AddIfNeeded(IDistributedApplicationBuilder builder, BeforeStartEvent startEvent)
    {
        var resources = startEvent.Model.Resources;
        var stacks = resources.OfType<ICloudFormationTemplateResource>()
            .Where(static stack => (stack is IStackResource && stack.GetType().Assembly == typeof(IStackResource).Assembly)
                || CdkFileUploadClient.FindFileList(stack.TemplatePath) is not null)
            .ToArray();
        var existing = resources.OfType<ICloudFormationTemplateResource>()
            .SingleOrDefault(static resource => resource.HasAnnotationOfType<Ownership>());

        if (stacks.Length == 0 && existing is null)
        {
            return;
        }

        if (resources.FirstOrDefault(resource => !ReferenceEquals(resource, existing)
                && string.Equals(resource.Name, Name, StringComparison.OrdinalIgnoreCase)) is { } namesake)
        {
            throw new DistributedApplicationException($"Resource '{namesake.Name}' conflicts with the reserved CDK bootstrap resource '{Name}'.");
        }

        if (resources.OfType<ICloudFormationResource>().FirstOrDefault(resource => !ReferenceEquals(resource, existing)
                && string.Equals(resource.StackName, Name, StringComparison.Ordinal)) is { } stackOwner)
        {
            throw new DistributedApplicationException($"Resource '{stackOwner.Name}' and the CDK bootstrap '{Name}' target the same CloudFormation stack '{Name}'.");
        }

        var bootstrap = existing is null
            ? new DetachedResourceBuilder(builder)
                .AddAWSCloudFormationTemplate(Name, CdkBootstrapManager.GetBootstrapTemplatePath())
                .WithAnnotation(new Ownership())
                .ExcludeFromManifest()
            : builder.CreateResourceBuilder(existing);
        // AWS walks the model in order. Putting a dependent first would block the same worker that runs the bootstrap.
        // A later sweep can find AWS resources inserted ahead of the existing bootstrap, so its position is checked every time.
        var firstAwsResource = resources.First(static resource => resource is IAWSResource);

        if (!ReferenceEquals(firstAwsResource, bootstrap.Resource))
        {
            resources.Remove(bootstrap.Resource);
            resources.Insert(resources.IndexOf(firstAwsResource), bootstrap.Resource);
        }

        foreach (var stack in stacks.Where(stack =>
                     !stack.Annotations.OfType<WaitAnnotation>().Any(wait => ReferenceEquals(wait.Resource, bootstrap.Resource))))
        {
            builder.CreateResourceBuilder(stack).WaitFor(bootstrap, WaitBehavior.StopOnResourceUnavailable);
        }

        if (existing is null)
        {
            _ = TranslateFailureAsync(bootstrap.Resource, startEvent.Services);
        }
    }

    private static async Task TranslateFailureAsync(ICloudFormationTemplateResource bootstrap, IServiceProvider services)
    {
        var logger = services.GetRequiredService<ResourceLoggerService>().GetLogger(bootstrap);
        var notifications = services.GetRequiredService<ResourceNotificationService>();
        var stopping = services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping;
        try
        {
            var state = await notifications.WaitForResourceAsync(bootstrap.Name, [KnownResourceStates.Running, AwsFailureState], stopping).ConfigureAwait(false);

            if (string.Equals(state, AwsFailureState, StringComparison.Ordinal))
            {
                await notifications.PublishUpdateAsync(bootstrap, snapshot => snapshot with
                {
                    State = new ResourceStateSnapshot(KnownResourceStates.FailedToStart, KnownResourceStateStyles.Error),
                }).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            return; // The host lifetime or the notification service ended.
        }
        catch (Exception exception)
        {
            LogObserverFailure(logger, exception);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Could not observe the CDK bootstrap provisioning result.")]
    private static partial void LogObserverFailure(ILogger logger, Exception exception);

    private sealed class Ownership : IResourceAnnotation;
}
