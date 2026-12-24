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
        var ignoresKeyCase = IgnoresKeyCase(context, profiles);
        await RejectForeignCredentialsAsync(context, emulator, style).ConfigureAwait(false);
        if (style != AwsConnectionStyle.Contained)
        {
            await RejectForeignFilesAsync(context, emulator, style, profiles).ConfigureAwait(false);
        }

        switch (style)
        {
            case AwsConnectionStyle.LocalStackClient:
                await RejectForeignEndpointsAsync(context, emulator, ignoresKeyCase).ConfigureAwait(false);
                await RejectIgnoredEndpointsAsync(context, emulator, style, ignoresKeyCase).ConfigureAwait(false);
                WriteLocalStackClient(variables, emulator);
                WriteStandardEndpoint(variables, emulator);
                break;
            case AwsConnectionStyle.AwsSdk:
                await RejectEnabledAsync(context, LocalStackClientSettings.UseLocalStack, emulator, style,
                    "turns on LocalStack.Client, which resolves endpoints differently from the AWS SDK settings").ConfigureAwait(false);
                await ValidateAndCanonicalizeGlobalEndpointAsync(context, emulator, ignoresKeyCase).ConfigureAwait(false);
                await RejectIgnoredEndpointsAsync(context, emulator, style, ignoresKeyCase).ConfigureAwait(false);
                variables[LocalStackClientSettings.UseLocalStack] = bool.FalseString;
                WriteStandardEndpoint(variables, emulator);
                break;
            case AwsConnectionStyle.Contained:
                variables[LocalStackClientSettings.UseLocalStack] = bool.FalseString;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(style), style, "The connection style is not a defined value.");
        }

        // A program with AWS files of its own works with a real account on purpose, and that account has a region of its own.
        var namesOwnFiles = style == AwsConnectionStyle.Contained
            && (profiles.FindValue(variables, AwsSdkSettings.ConfigFile) ?? profiles.FindValue(variables, AwsSdkSettings.CredentialsFile)) is not null;
        await WriteIdentityAsync(context, emulator.Identity, profiles, writesRegion: !namesOwnFiles).ConfigureAwait(false);
    }

    /// <summary>
    /// Writes the identity for the Lambda test tool and the API Gateway emulator. They get no endpoint: the tool's
    /// bundled AWS SDK signs for the wrong region when it receives an endpoint setting.
    /// </summary>
    internal static async Task ApplyLocalToolAsync(EnvironmentCallbackContext context, IAwsEmulatorBackend emulator,
        AwsProfileEnvironment profiles)
    {
        await RejectForeignCredentialsAsync(context, emulator, style: null).ConfigureAwait(false);
        await RejectForeignFilesAsync(context, emulator, style: null, profiles).ConfigureAwait(false);
        await WriteIdentityAsync(context, emulator.Identity, profiles).ConfigureAwait(false);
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
        else
        {
            // LocalStack.Client applies its own default to an absent token and rejects an empty one.
            variables.Remove(LocalStackClientSettings.SessionToken);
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

    /// <summary>
    /// Stops an inherited variable, or a profile field in the consumer's own AWS config file, from making the AWS SDK
    /// ignore the endpoint. An explicit <c>false</c> is needed: some SDKs read the profile field when the variable is absent.
    /// </summary>
    internal static void KeepEndpointsInForce(Dictionary<string, object> variables) =>
        variables[AwsSdkSettings.IgnoreConfiguredEndpointUrls] = bool.FalseString.ToLowerInvariant();

    private static async Task WriteIdentityAsync(EnvironmentCallbackContext context, AwsEmulatorIdentity identity, AwsProfileEnvironment profiles,
        bool writesRegion = true)
    {
        var variables = context.EnvironmentVariables;
        var inheritsAppHostEnvironment = InheritsAppHostEnvironment(context.Resource);

        // A program with AWS files of its own gets these keys too: when it forgets to name its profile, real AWS refuses them.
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

        if (writesRegion)
        {
            // The SDK reads the endpoint's region from these keys, not from the client: S3 takes the bucket location from it.
            // boto3 reads only AWS_DEFAULT_REGION.
            variables[AwsSdkSettings.Region] = identity.Region;
            variables[AwsSdkSettings.DefaultRegion] = identity.Region;
            variables[AwsSdkSettings.RegionConfig] = identity.Region;
        }

        variables[AwsSdkSettings.Ec2MetadataDisabled] = bool.TrueString.ToLowerInvariant();

        // A workload without the emulator endpoint may have its own. Its explicit choice to ignore endpoints stays.
        // Without a value it is no choice: Aspire drops null, and an inherited value would then take its place.
        var choosesItself = false;
        foreach (var key in IgnoreEndpointSpellings(variables, IgnoresKeyCase(context, profiles)))
        {
            if (variables.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(await ResolveAsync(context, value).ConfigureAwait(false)))
            {
                choosesItself = true;
            }
            else
            {
                variables.Remove(key);
            }
        }

        if (!choosesItself)
        {
            KeepEndpointsInForce(variables);
        }

        if (inheritsAppHostEnvironment)
        {
            profiles.Replace(variables, await EmulatorAwsFiles.WriteAsync(context, identity).ConfigureAwait(false));
        }
        else
        {
            AwsProfileEnvironment.Remove(variables);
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
                    "holds a credential that differs from the emulator's identity", isCredential: true);
            }
        }
    }

    /// <summary>A profile that a program names wins over the emulator's keys, so the developer's files could bring a real key.</summary>
    internal static async Task RejectForeignFilesAsync(EnvironmentCallbackContext context, IAwsEmulatorBackend emulator, AwsConnectionStyle? style,
        AwsProfileEnvironment profiles)
    {
        if (!InheritsAppHostEnvironment(context.Resource))
        {
            return;
        }

        var files = await EmulatorAwsFiles.WriteAsync(context, emulator.Identity).ConfigureAwait(false);
        foreach (var (key, own) in new[] { (AwsSdkSettings.ConfigFile, files.Config), (AwsSdkSettings.CredentialsFile, files.Credentials) })
        {
            if (profiles.FindValue(context.EnvironmentVariables, key) is { } value
                && await ResolveAsync(context, value).ConfigureAwait(false) != own)
            {
                throw Conflict(context.Resource, key, emulator, style, "names an AWS file that can hold real keys");
            }
        }
    }

    private static async Task RejectForeignEndpointsAsync(EnvironmentCallbackContext context, IAwsEmulatorBackend emulator, bool ignoresKeyCase)
    {
        var comparison = ignoresKeyCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        string? emulatorUrl = null;
        foreach (var (key, value) in context.EnvironmentVariables.ToArray())
        {
            if (!IsEndpointKey(key, comparison) || string.Equals(key, AwsSdkSettings.BedrockAgentCoreEndpoint, comparison))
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

    private static async Task RejectIgnoredEndpointsAsync(EnvironmentCallbackContext context, IAwsEmulatorBackend emulator,
        AwsConnectionStyle style, bool ignoresKeyCase)
    {
        foreach (var key in IgnoreEndpointSpellings(context.EnvironmentVariables, ignoresKeyCase))
        {
            await RejectEnabledAsync(context, key, emulator, style,
                "makes AWS SDKs ignore the emulator endpoint and call real AWS").ConfigureAwait(false);
            context.EnvironmentVariables.Remove(key);
        }
    }

    private static async Task RejectEnabledAsync(EnvironmentCallbackContext context, string key, IAwsEmulatorBackend emulator,
        AwsConnectionStyle style, string reason)
    {
        if (context.EnvironmentVariables.TryGetValue(key, out var value)
            && bool.TryParse(await ResolveAsync(context, value).ConfigureAwait(false), out var enabled) && enabled)
        {
            throw Conflict(context.Resource, key, emulator, style, reason);
        }
    }

    /// <summary>The key itself or, where native names ignore case, every spelling of it that is present.</summary>
    private static string[] Spellings(Dictionary<string, object> variables, string key, bool ignoresKeyCase) => ignoresKeyCase
        ? [.. variables.Keys.Where(candidate => string.Equals(candidate, key, StringComparison.OrdinalIgnoreCase))]
        : [key];

    /// <summary>The names under which the workload tells an AWS SDK to ignore endpoints, for the environment and .NET configuration.</summary>
    private static string[] IgnoreEndpointSpellings(Dictionary<string, object> variables, bool ignoresKeyCase) =>
    [
        .. Spellings(variables, AwsSdkSettings.IgnoreConfiguredEndpointUrls, ignoresKeyCase),
        .. variables.Keys.Where(static key => AwsSdkSettings.IsSameConfigurationKey(key, AwsSdkSettings.IgnoreConfiguredEndpointUrlsConfig)),
    ];

    private static async Task ValidateAndCanonicalizeGlobalEndpointAsync(EnvironmentCallbackContext context, IAwsEmulatorBackend emulator,
        bool ignoresKeyCase)
    {
        var variables = context.EnvironmentVariables;
        var keys = Spellings(variables, AwsSdkSettings.EndpointUrl, ignoresKeyCase);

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
                if (!SameEndpoint(candidate, emulatorUrl, requireRootPath: true))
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

    /// <summary>True for <c>AWS_ENDPOINT_URL</c> and every <c>AWS_ENDPOINT_URL_&lt;service&gt;</c> key.</summary>
    internal static bool IsEndpointKey(string key, StringComparison comparison = StringComparison.Ordinal) =>
        string.Equals(key, AwsSdkSettings.EndpointUrl, comparison)
        || (key.StartsWith(AwsSdkSettings.EndpointUrlPrefix, comparison) && key.Length > AwsSdkSettings.EndpointUrlPrefix.Length);

    private static bool SameEndpoint(string? candidate, string? emulator, bool requireRootPath = false)
    {
        try
        {
            return Uri.TryCreate(candidate, UriKind.Absolute, out var left) && Uri.TryCreate(emulator, UriKind.Absolute, out var right)
                && string.Equals(left.Scheme, right.Scheme, StringComparison.OrdinalIgnoreCase)
                && string.Equals(left.IdnHost, right.IdnHost, StringComparison.OrdinalIgnoreCase)
                && left.Port == right.Port
                && (requireRootPath ? left.AbsolutePath == "/" : left.AbsolutePath.Trim('/').Length == 0)
                && string.IsNullOrEmpty(left.Query);
        }
        catch (UriFormatException)
        {
            // A URI can parse successfully but fail IDN host conversion. It cannot match the emulator.
            return false;
        }
    }

    private static bool InheritsAppHostEnvironment(IResource resource) => !resource.IsContainer();

    private static bool IgnoresKeyCase(EnvironmentCallbackContext context, AwsProfileEnvironment profiles) =>
        profiles.IgnoresNativeKeyCase && InheritsAppHostEnvironment(context.Resource);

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
        AwsConnectionStyle? style, string reason, bool isCredential = false)
    {
        var connection = style is { } selected ? $"the {selected} connection style" : "its AWS local tool settings";
        // Contained keeps an endpoint of the workload, but no style keeps its credentials.
        var remedy = isCredential
            ? "Remove the setting."
            : $"Remove the setting, or call {ContainedCall} to keep the workload away from the emulator and the real cloud.";
        return new DistributedApplicationException(
            $"Resource '{workload.Name}' sets '{key}', which {reason}. The AWS cloud emulator '{emulator.Name}' auto-wires the " +
            $"workload with {connection}. {remedy}");
    }
}
