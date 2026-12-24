using Aspire.Hosting.ApplicationModel;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Aspire.Hosting.LocalStack.Shared;

internal sealed record LocalStackRuntimeImage(string Registry, string Image, string? Tag, string? Digest);

/// <summary>A LocalStack emulator, whose current image needs an activation token.</summary>
internal interface IActivatedLocalStack : IResource
{
    public LocalStackActivation Activation { get; }
}

/// <summary>Gives a LocalStack container its activation token, and stops one that needs a token and has none.</summary>
/// <param name="resource">The emulator.</param>
/// <param name="displayName">The name of the emulator in messages.</param>
/// <param name="image">The image that needs a token.</param>
/// <param name="waysToActivate">What a person can do besides configuring the token, as the end of that sentence.</param>
internal sealed partial class LocalStackActivation(ContainerResource resource, string displayName, LocalStackRuntimeImage image, string waysToActivate)
{
    internal const string AuthToken = "LOCALSTACK_AUTH_TOKEN";

    private bool _selected;
    private bool _callbackAdded;
    private int _overrideWarned;

    /// <summary>Gets or sets the parameter from <c>WithAuthToken</c>.</summary>
    internal IResourceBuilder<ParameterResource>? Parameter { get; set; }

    internal string? PreparedImageReference { get; set; }

    internal void ValidateBeforeStart(IDistributedApplicationBuilder builder, BeforeStartEvent startEvent)
    {
        if (!builder.ExecutionContext.IsRunMode || _selected)
        {
            return;
        }

        // The configured parameter must be in the model before start, so the source is chosen here.
        var parameter = Parameter?.Resource ?? CreateConfiguredParameter(builder, startEvent);
        if (parameter is not null)
        {
            builder.CreateResourceBuilder(resource).WithReferenceRelationship(parameter);
        }

        // The callback must follow every WithEnvironment the AppHost adds in time, so it is added as late as each path
        // allows: from the first start event, which follows ConnectionStringAvailableEvent. An explicit-start container
        // can be created, and its environment evaluated, before any start event; it binds when its endpoints are
        // allocated, which Aspire does once per run after every BeforeStart subscriber and before creating containers.
        builder.Eventing.Subscribe<ResourceEndpointsAllocatedEvent>(resource, (allocated, _) =>
        {
            // Aspire creates a persistent explicit-start container at application start, before any start event. Aspire has no
            // public API for a resource's effective lifetime, so every explicit-start resource binds at endpoint allocation.
            if (resource.HasAnnotationOfType<ExplicitStartupAnnotation>())
            {
                AddCallbackOnce(builder, parameter, allocated.Services);
            }

            return Task.CompletedTask;
        });
        builder.Eventing.Subscribe<BeforeResourceStartedEvent>(resource, (started, _) =>
        {
            // Each start, including a restart, evaluates the environment again and may warn again.
            Volatile.Write(ref _overrideWarned, 0);
            AddCallbackOnce(builder, parameter, started.Services);
            return Task.CompletedTask;
        });
        _selected = true;
    }

    private void AddCallbackOnce(IDistributedApplicationBuilder builder, ParameterResource? parameter, IServiceProvider services)
    {
        if (_callbackAdded)
        {
            return;
        }

        if (parameter is not null)
        {
            var logs = services.GetRequiredService<ResourceLoggerService>();
            builder.CreateResourceBuilder(resource).WithEnvironment(context => Bind(parameter, logs, context));
        }
        else
        {
            // Capture runs synchronously before the orchestrator can allocate endpoints or start resources.
            // A no-op callback added now could discard settings Aspire already gathered during BeforeStart.
            if (!RequiresActivationToken(PreparedImageReference, image))
            {
                return;
            }

            builder.CreateResourceBuilder(resource).WithEnvironment(RequireRawToken);
        }

        _callbackAdded = true;
    }

    internal static bool RequiresActivationToken(string? preparedImageReference, LocalStackRuntimeImage current)
    {
        // Docker Hub is the default registry for an unqualified reference.
        var unqualifiedReference = $"{current.Image}:{current.Tag}";
        var qualifiedReference = $"{current.Registry}/{unqualifiedReference}";
        return preparedImageReference == qualifiedReference || preparedImageReference == unqualifiedReference
            || (current.Registry == "docker.io" && preparedImageReference == $"index.docker.io/{unqualifiedReference}");
    }

    private ParameterResource? CreateConfiguredParameter(IDistributedApplicationBuilder builder, BeforeStartEvent startEvent)
    {
        if (string.IsNullOrWhiteSpace(builder.Configuration[AuthToken]))
        {
            return null;
        }

        var name = ParameterName(resource.Name);
        if (startEvent.Model.Resources.Any(existing => string.Equals(existing.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            throw new DistributedApplicationException(
                $"{displayName} resource '{resource.Name}' cannot create activation parameter '{name}' because that resource already exists. " +
                "Use WithAuthToken(parameter) to supply a secret parameter explicitly.");
        }

        return builder.AddParameterFromConfiguration(name, AuthToken, secret: true).Resource;
    }

    private void Bind(ParameterResource parameter, ResourceLoggerService logs, EnvironmentCallbackContext context)
    {
        // The first evaluation of a start is Aspire's dependency discovery, whose context has no logger, and its
        // result is cached. The resource's own log is the one place the warning reliably reaches.
        var variables = context.EnvironmentVariables;
        if (variables.ContainsKey(AuthToken) && Interlocked.Exchange(ref _overrideWarned, 1) == 0)
        {
            LogRawTokenReplaced(logs.GetLogger(resource), displayName, resource.Name, AuthToken);
        }

        variables[AuthToken] = parameter;
    }

    /// <summary>
    /// A literal counts when it is not blank. A parameter or expression counts without being resolved, because its
    /// value is only known once Aspire resolves it.
    /// </summary>
    private void RequireRawToken(EnvironmentCallbackContext context)
    {
        if (context.EnvironmentVariables.TryGetValue(AuthToken, out var raw) && raw is not null && (raw is not string text || !string.IsNullOrWhiteSpace(text)))
        {
            return;
        }

        throw new DistributedApplicationException(
            $"{displayName} resource '{resource.Name}' needs an activation token for image {image.Image}:{image.Tag}. " +
            $"Configure {AuthToken}{waysToActivate}. " +
            $"A blank {AuthToken} set with WithEnvironment does not count. " +
            "Prefer WithAuthToken(...) or configuration; a WithEnvironment value set after the package adds this check does not count.");
    }

    private static string ParameterName(string resourceName)
    {
        // Aspire rejects consecutive hyphens, so a truncated prefix that ends in one drops it before the suffix.
        const string suffix = "-auth-token";
        var prefix = resourceName[..Math.Min(resourceName.Length, EmulatorServiceRow.MaxNameLength - suffix.Length)].TrimEnd('-');
        var name = prefix + suffix;

        // Aspire compares resource names ignoring case. A name that already ends in the suffix would map to itself,
        // so the prefix gives up one more character.
        return string.Equals(name, resourceName, StringComparison.OrdinalIgnoreCase) ? prefix[..^1].TrimEnd('-') + suffix : name;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Emulator} resource '{ResourceName}' replaces the {Variable} value set with WithEnvironment by the activation token from WithAuthToken or AppHost configuration. Remove the WithEnvironment call.")]
    private static partial void LogRawTokenReplaced(ILogger logger, string emulator, string resourceName, string variable);
}

/// <summary>Reads the image that Aspire will start, after everybody has changed it. That image decides about the token.</summary>
internal sealed class LocalStackActivationImageCapture(DistributedApplicationModel model) : IHostedService
{
    internal static void Register(IServiceCollection services)
    {
        if (services.Any(descriptor => descriptor.ServiceType == typeof(LocalStackActivationImageCapture)))
        {
            return;
        }

        services.AddSingleton<LocalStackActivationImageCapture>();
        PreOrchestratorHostedService.Add<LocalStackActivationImageCapture>(services);
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        // Every StartingAsync has completed; no resource allocation or restart updates this snapshot.
        foreach (var emulator in model.Resources.OfType<IActivatedLocalStack>())
        {
            emulator.TryGetContainerImageName(out var reference);
            emulator.Activation.PreparedImageReference = reference;
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
