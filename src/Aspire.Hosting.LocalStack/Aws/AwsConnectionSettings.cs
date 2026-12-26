using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.LocalStack.Aws.Annotations;

namespace Aspire.Hosting.LocalStack.Aws;

/// <summary>
/// The only writer of the identity and endpoint settings that auto-wired workloads receive. Every value comes from the
/// backend's <see cref="IAwsEmulatorBackend.Edge"/> and <see cref="IAwsEmulatorBackend.Identity"/>.
/// </summary>
internal static class AwsConnectionSettings
{
    /// <summary>Selects the style: the workload's own choice, then the emulator option, then the workload type.</summary>
    internal static AwsConnectionStyle SelectStyle(IResource workload, IAwsEmulatorBackend emulator) =>
        workload.Annotations.OfType<AwsConnectionStyleAnnotation>().LastOrDefault()?.Style
        ?? emulator.ConnectionStyle
        ?? (workload is IDotnetProgramResource ? AwsConnectionStyle.LocalStackClient : AwsConnectionStyle.AwsSdk);

    /// <summary>Refuses conflicting settings that the workload already has, then writes the settings of one style.</summary>
    internal static async Task ApplyAsync(EnvironmentCallbackContext context, AwsConnectionStyle style, IAwsEmulatorBackend emulator,
        AwsProfileEnvironment profiles)
    {
        var workload = new AwsWorkloadEnvironment(context, emulator, profiles, style);
        await workload.RefuseForeignCredentialsAsync().ConfigureAwait(false);
        var files = await workload.PrepareFilesAsync().ConfigureAwait(false);

        switch (style)
        {
            case AwsConnectionStyle.LocalStackClient:
                await workload.RefuseForeignFilesAsync(files).ConfigureAwait(false);
                await workload.RefuseForeignEndpointsAsync().ConfigureAwait(false);
                await workload.RefuseIgnoredEndpointsAsync().ConfigureAwait(false);
                WriteLocalStackClient(workload.Variables, emulator);
                WriteEndpoint(workload.Variables, emulator);
                break;
            case AwsConnectionStyle.AwsSdk:
                await workload.RefuseForeignFilesAsync(files).ConfigureAwait(false);
                await workload.RefuseLocalStackClientAsync().ConfigureAwait(false);
                await workload.RefuseForeignGlobalEndpointAsync().ConfigureAwait(false);
                await workload.RefuseIgnoredEndpointsAsync().ConfigureAwait(false);
                workload.Variables[LocalStackClientSettings.UseLocalStack] = bool.FalseString;
                WriteEndpoint(workload.Variables, emulator);
                break;
            case AwsConnectionStyle.Contained:
                workload.Variables[LocalStackClientSettings.UseLocalStack] = bool.FalseString;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(style), style, "The connection style is not a defined value.");
        }

        // A program with AWS files of its own works with a real account on purpose, and that account has a region of its own.
        if (style != AwsConnectionStyle.Contained || !workload.NamesAwsFiles())
        {
            WriteRegion(workload.Variables, emulator.Identity);
        }

        await WriteIdentityAsync(workload, emulator.Identity).ConfigureAwait(false);
        profiles.Use(workload.Variables, files);
    }

    /// <summary>
    /// Writes the identity for the Lambda test tool and the API Gateway emulator. They get no endpoint: the tool's
    /// bundled AWS SDK signs for the wrong region when it receives an endpoint setting.
    /// </summary>
    internal static async Task ApplyLocalToolAsync(EnvironmentCallbackContext context, IAwsEmulatorBackend emulator,
        AwsProfileEnvironment profiles)
    {
        var tool = new AwsWorkloadEnvironment(context, emulator, profiles, style: null);
        await tool.RefuseForeignCredentialsAsync().ConfigureAwait(false);
        var files = await tool.PrepareFilesAsync().ConfigureAwait(false);
        await tool.RefuseForeignFilesAsync(files).ConfigureAwait(false);

        WriteRegion(tool.Variables, emulator.Identity);
        await WriteIdentityAsync(tool, emulator.Identity).ConfigureAwait(false);
        profiles.Use(tool.Variables, files);
    }

    /// <summary>
    /// The emulator URL for the consumer that resolves it, built from the same host and port references as the
    /// LocalStack.Client settings, never from a resolved URL. So each consumer resolves one address in both setting families.
    /// </summary>
    internal static ReferenceExpression EndpointUrl(EndpointReference edge) => ReferenceExpression.Create(
        $"{edge.Property(EndpointProperty.Scheme)}://{edge.Property(EndpointProperty.Host)}:{edge.Property(EndpointProperty.Port)}");

    /// <summary>True for <c>AWS_ENDPOINT_URL</c> and every <c>AWS_ENDPOINT_URL_&lt;service&gt;</c> key.</summary>
    internal static bool IsEndpointKey(string key, StringComparison comparison = StringComparison.Ordinal) =>
        string.Equals(key, AwsSdkSettings.EndpointUrl, comparison)
        || (key.StartsWith(AwsSdkSettings.EndpointUrlPrefix, comparison) && key.Length > AwsSdkSettings.EndpointUrlPrefix.Length);

    /// <summary>
    /// Stops an inherited variable, or a profile field in the consumer's own AWS config file, from making the AWS SDK
    /// ignore the endpoint. An explicit <c>false</c> is needed: some SDKs read the profile field when the variable is absent.
    /// </summary>
    internal static void KeepEndpointsInForce(Dictionary<string, object> variables) =>
        variables[AwsSdkSettings.IgnoreConfiguredEndpointUrls] = bool.FalseString.ToLowerInvariant();

    private static void WriteLocalStackClient(Dictionary<string, object> variables, IAwsEmulatorBackend emulator)
    {
        var identity = emulator.Identity;
        var edge = emulator.Edge;
        var usesSsl = string.Equals(edge.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
        variables[LocalStackClientSettings.UseLocalStack] = bool.TrueString;
        variables[LocalStackClientSettings.AccessKeyId] = identity.AccessKeyId;
        variables[LocalStackClientSettings.SecretAccessKey] = identity.SecretAccessKey;
        variables[LocalStackClientSettings.RegionName] = identity.Region;
        variables[LocalStackClientSettings.LocalStackHost] = ReferenceExpression.Create($"{edge.Property(EndpointProperty.Host)}");
        variables[LocalStackClientSettings.EdgePort] = ReferenceExpression.Create($"{edge.Property(EndpointProperty.Port)}");
        variables[LocalStackClientSettings.UseSsl] = usesSsl ? bool.TrueString : bool.FalseString;

        // LocalStack.Client applies its own default to an absent token and rejects an empty one.
        WriteOrRemove(variables, LocalStackClientSettings.SessionToken, identity.SessionToken);
    }

    /// <summary>The LocalStack.Client style carries it next to its own settings, so plain AWS SDK code in the same workload reaches the emulator.</summary>
    private static void WriteEndpoint(Dictionary<string, object> variables, IAwsEmulatorBackend emulator) =>
        variables[AwsSdkSettings.EndpointUrl] = EndpointUrl(emulator.Edge);

    /// <summary>
    /// The SDK reads the endpoint's region from these keys, not from the client: S3 takes the bucket location from it.
    /// boto3 reads only <c>AWS_DEFAULT_REGION</c>.
    /// </summary>
    private static void WriteRegion(Dictionary<string, object> variables, AwsEmulatorIdentity identity)
    {
        variables[AwsSdkSettings.Region] = identity.Region;
        variables[AwsSdkSettings.DefaultRegion] = identity.Region;
        variables[AwsSdkSettings.RegionConfig] = identity.Region;
    }

    /// <summary>A program with AWS files of its own gets these keys too: when it forgets to name its profile, real AWS refuses them.</summary>
    private static async Task WriteIdentityAsync(AwsWorkloadEnvironment workload, AwsEmulatorIdentity identity)
    {
        var variables = workload.Variables;
        variables[AwsSdkSettings.AccessKeyId] = identity.AccessKeyId;
        variables[AwsSdkSettings.SecretAccessKey] = identity.SecretAccessKey;
        variables[AwsSdkSettings.Ec2MetadataDisabled] = bool.TrueString.ToLowerInvariant();

        // A host process inherits the AppHost's environment. Without an explicit empty value it would pair an
        // inherited session token with the emulator's keys; the AWS SDK treats an empty token as no token.
        WriteOrRemove(variables, AwsSdkSettings.SessionToken, identity.SessionToken ?? (workload.InheritsFromAppHost ? string.Empty : null));

        // A workload without the emulator endpoint may have its own. Its explicit choice to ignore endpoints stays.
        var decidesItself = await workload.DecidesAboutEndpointsAsync().ConfigureAwait(false);

        if (!decidesItself)
        {
            KeepEndpointsInForce(variables);
        }
    }

    private static void WriteOrRemove(Dictionary<string, object> variables, string key, string? value)
    {
        if (value is null)
        {
            variables.Remove(key);
        }
        else
        {
            variables[key] = value;
        }
    }
}
