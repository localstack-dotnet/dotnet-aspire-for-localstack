using System.Globalization;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.LocalStack.Aws.Annotations;

namespace Aspire.Hosting.LocalStack.Aws;

/// <summary>
/// The only writer of the identity and endpoint settings that auto-wired workloads receive. Every value comes from the
/// backend's <see cref="IAwsEmulatorBackend.Edge"/> and <see cref="IAwsEmulatorBackend.Identity"/>.
/// </summary>
internal static class AwsConnectionSettings
{
    private const string ContainedCall = "WithAwsConnectionStyle(AwsConnectionStyle.Contained)";

    /// <summary>Selects the style: the workload's own choice, then the emulator option, then the workload type.</summary>
    internal static AwsConnectionStyle SelectStyle(IResource workload, IAwsEmulatorBackend emulator) =>
        workload.Annotations.OfType<AwsConnectionStyleAnnotation>().LastOrDefault()?.Style
        ?? emulator.ConnectionStyle
        ?? (workload is IDotnetProgramResource ? AwsConnectionStyle.LocalStackClient : AwsConnectionStyle.AwsSdk);

    /// <summary>
    /// The emulator URL for the consumer that resolves it, built from the same host and port references as the
    /// LocalStack.Client settings.
    /// </summary>
    internal static ReferenceExpression EndpointUrl(EndpointReference edge) => ReferenceExpression.Create(
        $"{edge.Property(EndpointProperty.Scheme)}://{edge.Property(EndpointProperty.Host)}:{edge.Property(EndpointProperty.Port)}");

    /// <summary>Rejects conflicting settings already on the workload, then writes the settings of one style.</summary>
    internal static async Task ApplyAsync(EnvironmentCallbackContext context, AwsConnectionStyle style, IAwsEmulatorBackend emulator,
        AwsProfileEnvironment profiles)
    {
        var variables = context.EnvironmentVariables;
        await RejectForeignCredentialsAsync(context, emulator, style).ConfigureAwait(false);
        switch (style)
        {
            case AwsConnectionStyle.LocalStackClient:
                await RejectForeignEndpointsAsync(context, emulator).ConfigureAwait(false);
                WriteLocalStackClient(variables, emulator);
                WriteStandardEndpoint(variables, emulator);
                break;
            case AwsConnectionStyle.AwsSdk:
                await RejectLocalStackProxyAsync(context, emulator).ConfigureAwait(false);
                await ValidateAndCanonicalizeGlobalEndpointAsync(context, emulator,
                    profiles.IgnoresNativeKeyCase && InheritsAppHostEnvironment(context.Resource)).ConfigureAwait(false);
                variables[LocalStackClientSettings.UseLocalStack] = bool.FalseString;
                WriteStandardEndpoint(variables, emulator);
                break;
            case AwsConnectionStyle.Contained:
                variables[LocalStackClientSettings.UseLocalStack] = bool.FalseString;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(style), style, "The connection style is not a defined value.");
        }

        WriteIdentity(context, emulator.Identity, profiles);
    }

    /// <summary>
    /// Writes the identity for the Lambda test tool and the API Gateway emulator. They get no endpoint: the tool's
    /// bundled AWS SDK signs for the wrong region when it receives an endpoint setting.
    /// </summary>
    internal static async Task ApplyLocalToolAsync(EnvironmentCallbackContext context, IAwsEmulatorBackend emulator,
        AwsProfileEnvironment profiles)
    {
        await RejectForeignCredentialsAsync(context, emulator, style: null).ConfigureAwait(false);
        WriteIdentity(context, emulator.Identity, profiles);
    }

    private static void WriteLocalStackClient(Dictionary<string, object> variables, IAwsEmulatorBackend emulator)
    {
        var identity = emulator.Identity;
        var edge = emulator.Edge;
        variables[LocalStackClientSettings.UseLocalStack] = bool.TrueString;
        variables[LocalStackClientSettings.AccessKeyId] = identity.AccessKeyId;
        variables[LocalStackClientSettings.SecretAccessKey] = identity.SecretAccessKey;
        if (identity.SessionToken is { } token)
        {
            variables[LocalStackClientSettings.SessionToken] = token;
        }

        variables[LocalStackClientSettings.RegionName] = identity.Region;
        variables[LocalStackClientSettings.LocalStackHost] = ReferenceExpression.Create($"{edge.Property(EndpointProperty.Host)}");
        variables[LocalStackClientSettings.UseSsl] =
            string.Equals(edge.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ? bool.TrueString : bool.FalseString;
        variables[LocalStackClientSettings.EdgePort] = ReferenceExpression.Create($"{edge.Property(EndpointProperty.Port)}");
    }

    /// <summary>
    /// Writes the global AWS endpoint. The LocalStack.Client style carries it next to its own settings, so plain AWS SDK
    /// code in the same workload reaches the emulator. The value is built from the same <c>Edge</c> host and port
    /// references as <c>LocalStack__Config__LocalStackHost</c> and <c>__EdgePort</c>, never from a resolved URL, so each
    /// consumer resolves one address in both setting families.
    /// </summary>
    private static void WriteStandardEndpoint(Dictionary<string, object> variables, IAwsEmulatorBackend emulator) =>
        variables[AwsSdkSettings.EndpointUrl] = EndpointUrl(emulator.Edge);

    private static void WriteIdentity(EnvironmentCallbackContext context, AwsEmulatorIdentity identity, AwsProfileEnvironment profiles)
    {
        var variables = context.EnvironmentVariables;
        var inheritsAppHostEnvironment = InheritsAppHostEnvironment(context.Resource);
        variables[AwsSdkSettings.AccessKeyId] = identity.AccessKeyId;
        variables[AwsSdkSettings.SecretAccessKey] = identity.SecretAccessKey;
        if (identity.SessionToken is { } token)
        {
            variables[AwsSdkSettings.SessionToken] = token;
        }
        else if (inheritsAppHostEnvironment)
        {
            // A host process inherits the AppHost's environment. Without an explicit empty value it would pair an
            // inherited session token with the emulator's keys; the AWS SDK treats an empty token as no token.
            variables[AwsSdkSettings.SessionToken] = string.Empty;
        }
        else
        {
            variables.Remove(AwsSdkSettings.SessionToken);
        }

        // The SDK reads the endpoint's region from these keys, not from the client: S3 takes the bucket location from it.
        variables[AwsSdkSettings.Region] = identity.Region;
        variables[AwsSdkSettings.RegionConfig] = identity.Region;
        variables[AwsSdkSettings.Ec2MetadataDisabled] = bool.TrueString.ToLowerInvariant();
        if (inheritsAppHostEnvironment)
        {
            profiles.Mask(variables);
        }
        else
        {
            variables.Remove(AwsSdkSettings.Profile);
            variables.Remove(AwsSdkSettings.ProfileConfig);
            variables.Remove(AwsSdkSettings.LegacyProfileConfig);
        }
    }

    private static async Task RejectForeignCredentialsAsync(EnvironmentCallbackContext context, IAwsEmulatorBackend emulator, AwsConnectionStyle? style)
    {
        var identity = emulator.Identity;
        (string Key, string Expected)[] credentials =
        [
            (AwsSdkSettings.AccessKeyId, identity.AccessKeyId),
            (AwsSdkSettings.SecretAccessKey, identity.SecretAccessKey),
            (AwsSdkSettings.SessionToken, identity.SessionToken ?? string.Empty),
        ];
        foreach (var (key, expected) in credentials)
        {
            if (context.EnvironmentVariables.TryGetValue(key, out var value)
                && !string.Equals(await ResolveAsync(context, value).ConfigureAwait(false) ?? string.Empty, expected, StringComparison.Ordinal))
            {
                throw Conflict(context.Resource, key, emulator, style,
                    "holds a credential that differs from the emulator's identity");
            }
        }
    }

    private static async Task RejectForeignEndpointsAsync(EnvironmentCallbackContext context, IAwsEmulatorBackend emulator)
    {
        string? emulatorUrl = null;
        foreach (var (key, value) in context.EnvironmentVariables.ToArray())
        {
            if (!IsEndpointKey(key) || string.Equals(key, AwsSdkSettings.BedrockAgentCoreEndpoint, StringComparison.Ordinal))
            {
                continue;
            }

            emulatorUrl ??= await ResolveAsync(context, EndpointUrl(emulator.Edge)).ConfigureAwait(false);
            if (!SameEndpoint(await ResolveAsync(context, value).ConfigureAwait(false), emulatorUrl))
            {
                throw Conflict(context.Resource, key, emulator, AwsConnectionStyle.LocalStackClient,
                    "points at an endpoint other than the emulator, which LocalStack.Client does not use");
            }
        }
    }

    private static async Task RejectLocalStackProxyAsync(EnvironmentCallbackContext context, IAwsEmulatorBackend emulator)
    {
        if (context.EnvironmentVariables.TryGetValue(LocalStackClientSettings.UseLocalStack, out var value)
            && bool.TryParse(await ResolveAsync(context, value).ConfigureAwait(false), out var enabled) && enabled)
        {
            throw Conflict(context.Resource, LocalStackClientSettings.UseLocalStack, emulator, AwsConnectionStyle.AwsSdk,
                "turns on LocalStack.Client, which resolves endpoints differently from the AWS SDK settings");
        }
    }

    private static async Task ValidateAndCanonicalizeGlobalEndpointAsync(EnvironmentCallbackContext context, IAwsEmulatorBackend emulator,
        bool ignoresKeyCase)
    {
        var variables = context.EnvironmentVariables;
        string[] keys = ignoresKeyCase
            ? [.. variables.Keys.Where(key => string.Equals(key, AwsSdkSettings.EndpointUrl, StringComparison.OrdinalIgnoreCase))]
            : [AwsSdkSettings.EndpointUrl];

        string? emulatorUrl = null;
        foreach (var key in keys)
        {
            if (!variables.TryGetValue(key, out var value) || value is null)
            {
                continue;
            }

            if (value is IResourceBuilder<IResource> { Resource: IValueProvider provider })
            {
                value = provider;
            }

            if (await ResolveAsync(context, value).ConfigureAwait(false) is { } candidate)
            {
                emulatorUrl ??= await ResolveAsync(context, EndpointUrl(emulator.Edge)).ConfigureAwait(false);
                if (!MatchesAwsSdkEndpoint(candidate, emulatorUrl))
                {
                    throw Conflict(context.Resource, key, emulator, AwsConnectionStyle.AwsSdk,
                        "points at an endpoint other than the emulator");
                }
            }
        }

        foreach (var key in keys.Where(key => !string.Equals(key, AwsSdkSettings.EndpointUrl, StringComparison.Ordinal)))
        {
            variables.Remove(key);
        }
    }

    private static bool MatchesAwsSdkEndpoint(string candidate, string? emulator)
    {
        try
        {
            return SameEndpoint(candidate, emulator, requireRootPath: true);
        }
        catch (UriFormatException)
        {
            // A URI can parse successfully but fail IDN host conversion. It cannot match the emulator.
            return false;
        }
    }

    /// <summary>True for <c>AWS_ENDPOINT_URL</c> and every <c>AWS_ENDPOINT_URL_&lt;service&gt;</c> key.</summary>
    internal static bool IsEndpointKey(string key, StringComparison comparison = StringComparison.Ordinal) =>
        string.Equals(key, AwsSdkSettings.EndpointUrl, comparison)
        || (key.StartsWith(AwsSdkSettings.EndpointUrlPrefix, comparison) && key.Length > AwsSdkSettings.EndpointUrlPrefix.Length);

    private static bool SameEndpoint(string? candidate, string? emulator, bool requireRootPath = false) =>
        Uri.TryCreate(candidate, UriKind.Absolute, out var left) && Uri.TryCreate(emulator, UriKind.Absolute, out var right)
        && string.Equals(left.Scheme, right.Scheme, StringComparison.OrdinalIgnoreCase)
        && string.Equals(left.IdnHost, right.IdnHost, StringComparison.OrdinalIgnoreCase)
        && left.Port == right.Port
        && (requireRootPath ? left.AbsolutePath == "/" : left.AbsolutePath.Trim('/').Length == 0)
        && string.IsNullOrEmpty(left.Query);

    private static bool InheritsAppHostEnvironment(IResource resource) => !resource.IsContainer();

    /// <summary>Resolves a value the way the consumer sees it, on the network its own process runs in.</summary>
    private static async Task<string?> ResolveAsync(EnvironmentCallbackContext context, object value) => value switch
    {
        string text => text,
        IValueProvider provider => await provider.GetValueAsync(new ValueProviderContext
        {
            ExecutionContext = context.ExecutionContext,
            Caller = context.Resource,
            Network = context.Resource.IsContainer()
                ? KnownNetworkIdentifiers.DefaultAspireContainerNetwork
                : KnownNetworkIdentifiers.LocalhostNetwork,
        }, context.CancellationToken).ConfigureAwait(false),
        _ => Convert.ToString(value, CultureInfo.InvariantCulture),
    };

    private static DistributedApplicationException Conflict(IResource workload, string key, IAwsEmulatorBackend emulator,
        AwsConnectionStyle? style, string reason)
    {
        var connection = style is { } selected ? $"the {selected} connection style" : "its AWS local tool settings";
        // A contained workload has no other style to offer, and an AWS local tool (no style) ignores styles.
        var remedy = style is null or AwsConnectionStyle.Contained
            ? "Remove the setting."
            : $"Remove the setting, or call {ContainedCall} to keep the workload away from the emulator and the real cloud.";
        return new DistributedApplicationException(
            $"Resource '{workload.Name}' sets '{key}', which {reason}. The AWS cloud emulator '{emulator.Name}' auto-wires the " +
            $"workload with {connection}. {remedy}");
    }
}
