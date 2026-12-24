using System.Collections.Concurrent;
using System.Globalization;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Azure;
using Aspire.Hosting.LocalStack.Azure.Bridge.Annotations;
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
    private readonly Func<IAzureEmulatorBackend?> _resolveEnabledEmulator;
    private readonly AzureBicepCompilerPreflight _compilerPreflight;
    private readonly ConcurrentDictionary<Task, byte> _watchedTasks = new();
    private readonly SemaphoreSlim _armTargetLock = new(1, 1);
    private Uri? _configuredArmEndpoint;
    private HttpClient? _armHttpClient;

    internal AzureProvisioningObserver(
        Func<IAzureEmulatorBackend?> resolveEnabledEmulator,
        AzureBicepCompilerPreflight? compilerPreflight = null)
    {
        ArgumentNullException.ThrowIfNull(resolveEnabledEmulator);
        _resolveEnabledEmulator = resolveEnabledEmulator;
        _compilerPreflight = compilerPreflight ?? new AzureBicepCompilerPreflight();
    }

    public void Dispose()
    {
        _armHttpClient?.Dispose();
        _armHttpClient = null;
        _armTargetLock.Dispose();
    }

    internal async Task OnBeforeResourceStartedAsync(BeforeResourceStartedEvent startedEvent, CancellationToken cancellationToken)
    {
        var emulator = _resolveEnabledEmulator();
        if (emulator is null)
        {
            return;
        }

        if (ReferenceEquals(startedEvent.Resource, emulator))
        {
            // A restarted emulator keeps its address but can present a new CA, so the next deployment needs a new transport.
            await _armTargetLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            _configuredArmEndpoint = null;
            _armTargetLock.Release();
            return;
        }

        var azureResource = ResolveAzureResource(startedEvent.Resource);
        if (azureResource is not AzureBicepResource bicepResource
            || bicepResource.IsContainer()
            || bicepResource.IsEmulator()
            || !IsAdoptedOrChildOfAdopted(startedEvent.Resource, bicepResource, emulator))
        {
            return;
        }

        var lifetime = startedEvent.Services.GetRequiredService<IHostApplicationLifetime>();
        var logger = startedEvent.Services.GetRequiredService<ILoggerFactory>().CreateLogger<AzureProvisioningObserver>();

        if (azureResource.ProvisioningTaskCompletionSource?.Task is { } provisioningTask
            && _watchedTasks.TryAdd(provisioningTask, 0))
        {
            _ = ObserveProvisioningTaskAsync(provisioningTask, azureResource.Name, emulator.BackendDisplayName, lifetime, logger);
        }

        // Verify the compiler prerequisite only for adopted Bicep resources, before any ARM request.
        await _compilerPreflight.EnsureCompilerAvailableAsync(azureResource.Name, emulator.BackendDisplayName, cancellationToken)
            .ConfigureAwait(false);

        var notifications = startedEvent.Services.GetRequiredService<ResourceNotificationService>();
        await notifications.WaitForResourceHealthyAsync(
            emulator.Name,
            WaitBehavior.StopOnResourceUnavailable,
            cancellationToken).ConfigureAwait(false);

        await emulator.EnsureArmReadyAsync(cancellationToken).ConfigureAwait(false);
        await EnsureArmTargetConfiguredAsync(startedEvent.Services, emulator, cancellationToken).ConfigureAwait(false);
    }

    internal static string FormatSanitizedCause(Exception failure)
    {
        ArgumentNullException.ThrowIfNull(failure);

        for (var current = failure; current is not null; current = current.InnerException)
        {
            switch (current)
            {
                case AzureBicepCompilerUnavailableException compilerUnavailable:
                    return compilerUnavailable.SanitizedReason;
                case AzureOutputValidationException outputValidation:
                    return outputValidation.SanitizedReason;
                case DistributedApplicationException guardFailure
                    when ArmTargetGuard.GetSanitizedReason(guardFailure) is { } reason:
                    return reason;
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
                default:
                    if (string.Equals(current.GetType().Name, "AzureCliNotOnPathException", StringComparison.Ordinal))
                    {
                        return "Bicep compiler prerequisite is missing or unavailable";
                    }

                    break;
            }
        }

        return failure.GetType().Name;
    }

    private async Task EnsureArmTargetConfiguredAsync(
        IServiceProvider services,
        IAzureEmulatorBackend emulator,
        CancellationToken cancellationToken)
    {
        var expectedEndpoint = emulator.GetLocalArmEndpoint();
        if (_configuredArmEndpoint is not null && Equals(_configuredArmEndpoint, expectedEndpoint))
        {
            var currentOptions = ArmTargetGuard.ResolveArmClientOptionsOrThrow(services);
            ArmTargetGuard.VerifyTargetMatchesSelectedEmulatorOrThrow(currentOptions, expectedEndpoint, emulator.BackendDisplayName);
            return;
        }

        await _armTargetLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_configuredArmEndpoint is not null && Equals(_configuredArmEndpoint, expectedEndpoint))
            {
                var currentOptions = ArmTargetGuard.ResolveArmClientOptionsOrThrow(services);
                ArmTargetGuard.VerifyTargetMatchesSelectedEmulatorOrThrow(currentOptions, expectedEndpoint, emulator.BackendDisplayName);
                return;
            }

            HttpClient? armHttpClient = null;
            try
            {
                armHttpClient = CreateLocalArmHttpClient(expectedEndpoint, emulator);
                ArmTargetGuard.ConfigureAndVerifyLocalTarget(
                    services,
                    expectedEndpoint,
                    emulator.ArmAudience,
                    armHttpClient,
                    emulator.BackendDisplayName);

                var previousClient = _armHttpClient;
                _armHttpClient = armHttpClient;
                armHttpClient = null;
                _configuredArmEndpoint = expectedEndpoint;
                previousClient?.Dispose();
            }
            finally
            {
                armHttpClient?.Dispose();
            }
        }
        finally
        {
            _armTargetLock.Release();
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

    private static bool IsAdoptedOrChildOfAdopted(IResource resource, AzureBicepResource bicepResource, IAzureEmulatorBackend emulator)
    {
        if (HasAdoptedAnnotation(resource, emulator) || HasAdoptedAnnotation(bicepResource, emulator))
        {
            return true;
        }

        var visited = new HashSet<IResource>(ReferenceEqualityComparer.Instance);
        var current = resource is IResourceWithParent withParent ? withParent.Parent : null;
        while (current is not null && visited.Add(current))
        {
            if (HasAdoptedAnnotation(current, emulator))
            {
                return true;
            }

            current = current is IResourceWithParent parent ? parent.Parent : null;
        }

        return false;
    }

    private static bool HasAdoptedAnnotation(IResource resource, IAzureEmulatorBackend emulator) =>
        resource.Annotations.OfType<AzureAdoptedResourceAnnotation>()
            .Any(annotation => ReferenceEquals(annotation.Emulator, emulator));

    [LoggerMessage(Level = LogLevel.Error,
        Message = "Local Azure deployment rejected for '{ResourceName}' on {BackendName}: {SanitizedCause}.")]
    private static partial void LogDeploymentRejected(ILogger logger, string resourceName, string backendName, string sanitizedCause);

    [LoggerMessage(Level = LogLevel.Debug,
        Message = "Local Azure deployment observation stopped for '{ResourceName}' on {BackendName} due to cancellation or host shutdown.")]
    private static partial void LogDeploymentCanceled(ILogger logger, string resourceName, string backendName);
}
