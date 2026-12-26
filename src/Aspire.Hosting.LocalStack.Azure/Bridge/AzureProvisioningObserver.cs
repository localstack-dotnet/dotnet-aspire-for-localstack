using System.Collections.Concurrent;
using System.Globalization;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Azure;
using Azure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Aspire.Hosting.LocalStack.Azure.Bridge;

/// <summary>
/// Guards Aspire's stock run-mode Azure provisioner: before a deployment it needs a Bicep compiler, a healthy emulator
/// and an ARM client that targets the emulator, and a rejected deployment stops the host with a sanitized reason.
/// </summary>
internal sealed partial class AzureProvisioningObserver : IDisposable
{
    private readonly IAzureEmulatorBackend _emulator;
    private readonly AzureBicepCompilerPreflight _compilerPreflight;
    private readonly ConcurrentDictionary<Task, byte> _watchedTasks = new();
    private readonly Lock _armTargetSync = new();
    private Uri? _configuredArmEndpoint;
    private HttpClient? _armHttpClient;

    internal AzureProvisioningObserver(IAzureEmulatorBackend emulator, AzureBicepCompilerPreflight? compilerPreflight = null)
    {
        _emulator = emulator;
        _compilerPreflight = compilerPreflight ?? new AzureBicepCompilerPreflight();
    }

    public void Dispose() => _armHttpClient?.Dispose();

    internal async Task OnBeforeResourceStartedAsync(BeforeResourceStartedEvent startedEvent, CancellationToken cancellationToken)
    {
        if (ReferenceEquals(startedEvent.Resource, _emulator))
        {
            // A restarted emulator keeps its address but can present a new CA, so the next deployment needs a new transport.
            lock (_armTargetSync)
            {
                _configuredArmEndpoint = null;
            }

            return;
        }

        var azureResource = ResolveAzureResource(startedEvent.Resource);

        if (azureResource is not AzureBicepResource bicepResource
            || bicepResource.IsContainer()
            || bicepResource.IsEmulator())
        {
            return;
        }

        var lifetime = startedEvent.Services.GetRequiredService<IHostApplicationLifetime>();
        var logger = startedEvent.Services.GetRequiredService<ILoggerFactory>().CreateLogger<AzureProvisioningObserver>();

        if (azureResource.ProvisioningTaskCompletionSource?.Task is { } provisioningTask
            && _watchedTasks.TryAdd(provisioningTask, 0))
        {
            _ = ObserveProvisioningTaskAsync(provisioningTask, azureResource.Name, _emulator.BackendDisplayName, lifetime, logger);
        }

        // Verify the compiler prerequisite only for adopted Bicep resources, before any ARM request.
        await _compilerPreflight.EnsureCompilerAvailableAsync(azureResource.Name, _emulator.BackendDisplayName, cancellationToken)
            .ConfigureAwait(false);

        var notifications = startedEvent.Services.GetRequiredService<ResourceNotificationService>();
        await notifications.WaitForResourceHealthyAsync(
            _emulator.Name,
            WaitBehavior.StopOnResourceUnavailable,
            cancellationToken).ConfigureAwait(false);

        await _emulator.EnsureArmReadyAsync(cancellationToken).ConfigureAwait(false);
        EnsureArmTargetConfigured(startedEvent.Services);
    }

    internal static string FormatSanitizedCause(Exception failure)
    {
        for (var current = failure; current is not null; current = current.InnerException)
        {
            switch (current)
            {
                case AzureDeploymentRejectedException rejected:
                    return rejected.Message;
                // The field accessor reports a renamed or retyped field as MissingFieldException and an unresolvable
                // provider type as TypeLoadException; native-load failures derive from TypeLoadException but are not seam drift.
                case MissingFieldException:
                case TypeLoadException when current is not (DllNotFoundException or EntryPointNotFoundException):
                    return ArmTargetGuard.SeamUnavailableReason;
                // The first request of a deployment, a read, gets this answer. The reason is our own text and copies nothing from it.
                case RequestFailedException { Status: 501 } refused
                    when refused.Message.Contains("not part of your LocalStack license", StringComparison.Ordinal):
                    return "the LocalStack license behind the activation token does not include the Azure emulator. " +
                        "Use a license that includes it, or AddFlociForAzure";
                case RequestFailedException { Status: >= 200 and < 300 }:
                    // The emulator accepted the deployment and failed later. The status belongs to the question about its progress.
                    return "the emulator could not deploy the template; the log of the resource says why";
                case RequestFailedException requestFailed:
                    // ErrorCode, Message, Content and Headers come from the provider and can echo secrets, so the package never logs them.
                    return string.Create(CultureInfo.InvariantCulture, $"ARM deployment rejected with HTTP {requestFailed.Status}");
                case InvalidOperationException invalidOp
                    when invalidOp.Message.StartsWith("Failed to compile bicep file:", StringComparison.Ordinal):
                    return "Bicep template compilation failed";
            }
        }

        return failure.GetType().Name;
    }

    private void EnsureArmTargetConfigured(IServiceProvider services)
    {
        var expectedEndpoint = _emulator.GetLocalArmEndpoint();
        lock (_armTargetSync)
        {
            if (Equals(_configuredArmEndpoint, expectedEndpoint))
            {
                ArmTargetGuard.VerifyTargetMatchesSelectedEmulatorOrThrow(
                    ArmTargetGuard.ResolveArmClientOptionsOrThrow(services), expectedEndpoint, _emulator.BackendDisplayName);
                return;
            }

            _armHttpClient?.Dispose();
            _armHttpClient = CreateLocalArmHttpClient(expectedEndpoint, _emulator);
            ArmTargetGuard.ConfigureAndVerifyLocalTarget(services, expectedEndpoint, _emulator.ArmAudience, _armHttpClient, _emulator.BackendDisplayName);
            _configuredArmEndpoint = expectedEndpoint;
        }
    }

    private static HttpClient CreateLocalArmHttpClient(Uri expectedEndpoint, IAzureEmulatorBackend emulator)
    {
        HttpMessageHandler? innerHandler = null;
        LocalArmDelegatingHandler? validatingHandler = null;
        try
        {
            innerHandler = emulator.CreateLocalArmTransportHandler();
            validatingHandler = new LocalArmDelegatingHandler(
                innerHandler,
                expectedEndpoint,
                emulator.BackendDisplayName,
                emulator.TranslateAdvertisedStorageEndpoint,
                emulator.TranslateServiceAddress);
            innerHandler = null;

            var client = new HttpClient(validatingHandler, disposeHandler: true);
            validatingHandler = null;
            return client;
        }
        finally
        {
            validatingHandler?.Dispose();
            innerHandler?.Dispose();
        }
    }

    private async Task ObserveProvisioningTaskAsync(
        Task task,
        string resourceName,
        string backendDisplayName,
        IHostApplicationLifetime lifetime,
        ILogger logger)
    {
        try
        {
            await task.WaitAsync(lifetime.ApplicationStopping).ConfigureAwait(false);
        }
        catch (Exception) when (task.IsFaulted && task.Exception is { InnerExceptions.Count: > 0 } aggregate)
        {
            var failure = aggregate.InnerExceptions[0];

            if (IsPropagatedDependencyFailure(failure))
            {
                return;
            }

            var sanitizedCause = FormatSanitizedCause(failure);
            LogDeploymentRejected(logger, resourceName, backendDisplayName, sanitizedCause);

            if (Environment.ExitCode == 0)
            {
                Environment.ExitCode = 1;
            }

            lifetime.StopApplication();
        }
        catch (OperationCanceledException) when (task.IsCanceled || lifetime.ApplicationStopping.IsCancellationRequested)
        {
            // Shutdown or cancellation is not a deployment rejection.
            LogDeploymentCanceled(logger, resourceName, backendDisplayName);
        }
    }

    private bool IsPropagatedDependencyFailure(Exception failure)
    {
        for (var current = failure.InnerException; current is not null; current = current.InnerException)
        {
            if (_watchedTasks.Keys.Any(other => other.Exception?.InnerExceptions.Contains(current) == true))
            {
                return true;
            }
        }

        return false;
    }

    private static IAzureResource? ResolveAzureResource(IResource resource) =>
        resource as IAzureResource
        ?? resource.Annotations.OfType<AzureBicepResourceAnnotation>().SingleOrDefault()?.Resource;

    [LoggerMessage(Level = LogLevel.Error,
        Message = "Local Azure deployment rejected for '{ResourceName}' on {BackendName}: {SanitizedCause}.")]
    private static partial void LogDeploymentRejected(ILogger logger, string resourceName, string backendName, string sanitizedCause);

    [LoggerMessage(Level = LogLevel.Debug,
        Message = "Local Azure deployment observation stopped for '{ResourceName}' on {BackendName} due to cancellation or host shutdown.")]
    private static partial void LogDeploymentCanceled(ILogger logger, string resourceName, string backendName);
}
