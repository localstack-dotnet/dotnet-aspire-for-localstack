using System.Globalization;
using Aspire.Hosting.ApplicationModel;

namespace Aspire.Hosting.LocalStack.Aws;

/// <summary>
/// The settings that one workload already has, read as its own process will see them. Refuses each one that would take the workload to
/// another place than the connection style promises. Lives for one evaluation of the workload's environment.
/// </summary>
/// <param name="context">What Aspire gives to the callback of the workload.</param>
/// <param name="emulator">The emulator that the workload is wired to.</param>
/// <param name="profiles">The rules for profiles and names in the AppHost's own environment.</param>
/// <param name="style">The connection style, or null for the local tools of AWS, which have none.</param>
internal sealed class AwsWorkloadEnvironment(EnvironmentCallbackContext context, IAwsEmulatorBackend emulator, AwsProfileEnvironment profiles, AwsConnectionStyle? style)
{
    private string? _emulatorUrl;

    internal Dictionary<string, object> Variables => context.EnvironmentVariables;

    /// <summary>Whether the workload is a process on the machine. Such a process sees every variable of the AppHost that it does not set itself.</summary>
    internal bool InheritsFromAppHost { get; } = !context.Resource.IsContainer();

    /// <summary>Whether two spellings of a name are one variable for the workload, as for a process on Windows.</summary>
    private bool IgnoresKeyCase => profiles.IgnoresNativeKeyCase && InheritsFromAppHost;

    private StringComparison KeyComparison => IgnoresKeyCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>
    /// Gives a host process the AWS files of the emulator in place of the developer's, and takes every profile from a container. The last step
    /// of an evaluation: the programs of an AppHost share the files, and one of them can change a file while a value is still awaited.
    /// </summary>
    internal async Task ReplaceProfilesAsync()
    {
        var files = InheritsFromAppHost ? await WriteFilesAsync().ConfigureAwait(false) : null;
        profiles.Use(Variables, files);
    }

    internal bool NamesAwsFiles() =>
        profiles.FindValue(Variables, AwsSdkSettings.ConfigFile) is not null || profiles.FindValue(Variables, AwsSdkSettings.CredentialsFile) is not null;

    internal async Task RefuseForeignCredentialsAsync()
    {
        var identity = emulator.Identity;
        await RefuseAsync(AwsSdkSettings.AccessKeyId, identity.AccessKeyId).ConfigureAwait(false);
        await RefuseAsync(AwsSdkSettings.SecretAccessKey, identity.SecretAccessKey).ConfigureAwait(false);
        await RefuseAsync(AwsSdkSettings.SessionToken, identity.SessionToken ?? string.Empty).ConfigureAwait(false);

        foreach (var key in Variables.Keys.Where(key => AwsSdkSettings.BringsAnIdentity(key, KeyComparison)).ToArray())
        {
            await RefuseAsync(key, string.Empty).ConfigureAwait(false);
        }

        async Task RefuseAsync(string key, string expected)
        {
            if (!Variables.TryGetValue(key, out var value))
            {
                return;
            }

            var credential = await ResolveAsync(value).ConfigureAwait(false);

            if ((credential ?? string.Empty) != expected)
            {
                // Contained keeps an endpoint of the workload, but no style keeps its credentials.
                throw Conflict(key, "holds a credential that differs from the emulator's identity", "Remove the setting.");
            }
        }
    }

    /// <summary>A profile that a program names wins over the emulator's keys, so the developer's files could bring a real key.</summary>
    internal async Task RefuseForeignFilesAsync()
    {
        if (!InheritsFromAppHost || !NamesAwsFiles())
        {
            return;
        }

        var files = await WriteFilesAsync().ConfigureAwait(false);
        await RefuseAsync(AwsSdkSettings.ConfigFile, files.Config).ConfigureAwait(false);
        await RefuseAsync(AwsSdkSettings.CredentialsFile, files.Credentials).ConfigureAwait(false);

        async Task RefuseAsync(string key, string own)
        {
            if (profiles.FindValue(Variables, key) is not { } value)
            {
                return;
            }

            var path = await ResolveAsync(value).ConfigureAwait(false);

            if (path != own)
            {
                throw Conflict(key, "names an AWS file that can hold real keys");
            }
        }
    }

    /// <summary>LocalStack.Client has one address for every service, so an endpoint for a single service has to be the emulator too.</summary>
    internal async Task RefuseForeignEndpointsAsync()
    {
        foreach (var (key, value) in Variables.ToArray())
        {
            if (!AwsConnectionSettings.IsEndpointKey(key, KeyComparison) || string.Equals(key, AwsSdkSettings.BedrockAgentCoreEndpoint, KeyComparison))
            {
                continue;
            }

            var endpoint = await ResolveAsync(value).ConfigureAwait(false);

            if (!await IsEmulatorAsync(endpoint).ConfigureAwait(false))
            {
                throw Conflict(key, "points at an endpoint other than the emulator, which LocalStack.Client does not use");
            }
        }
    }

    /// <summary>Checks the endpoint for all services, and leaves one spelling of its name for the value that follows.</summary>
    internal async Task RefuseForeignGlobalEndpointAsync()
    {
        var keys = Spellings(AwsSdkSettings.EndpointUrl);

        foreach (var key in keys)
        {
            var value = Variables.GetValueOrDefault(key);

            if (value is IResourceBuilder<IResource> { Resource: IValueProvider provider })
            {
                value = provider;
            }

            var endpoint = value is null ? null : await ResolveAsync(value).ConfigureAwait(false);

            if (endpoint is not null && !await IsEmulatorAsync(endpoint, requireRootPath: true).ConfigureAwait(false))
            {
                throw Conflict(key, "points at an endpoint other than the emulator");
            }
        }

        foreach (var key in keys.Where(static key => key != AwsSdkSettings.EndpointUrl))
        {
            Variables.Remove(key);
        }
    }

    /// <summary>Refuses a workload that turns endpoints off, and takes away the names that say nothing else.</summary>
    internal async Task RefuseIgnoredEndpointsAsync()
    {
        foreach (var key in IgnoreEndpointSpellings())
        {
            await RefuseEnabledAsync(key, "makes AWS SDKs ignore the emulator endpoint and call real AWS").ConfigureAwait(false);
            Variables.Remove(key);
        }
    }

    internal Task RefuseLocalStackClientAsync() =>
        RefuseEnabledAsync(LocalStackClientSettings.UseLocalStack, "turns on LocalStack.Client, which resolves endpoints differently from the AWS SDK settings");

    /// <summary>
    /// Takes away each choice about ignoring endpoints that has no value. It is no choice: Aspire drops null, and an inherited value would then
    /// take its place.
    /// </summary>
    internal async Task DropEmptyEndpointChoicesAsync()
    {
        foreach (var key in IgnoreEndpointSpellings())
        {
            var value = Variables.TryGetValue(key, out var raw) ? await ResolveAsync(raw).ConfigureAwait(false) : null;

            if (string.IsNullOrWhiteSpace(value))
            {
                Variables.Remove(key);
            }
        }
    }

    /// <summary>Whether the workload says itself if an AWS SDK ignores endpoints.</summary>
    internal bool HasEndpointChoice() => IgnoreEndpointSpellings().Any(Variables.ContainsKey);

    private Task<EmulatorAwsFiles> WriteFilesAsync() => EmulatorAwsFiles.WriteAsync(context, emulator.Identity);

    private async Task RefuseEnabledAsync(string key, string reason)
    {
        var value = Variables.TryGetValue(key, out var raw) ? await ResolveAsync(raw).ConfigureAwait(false) : null;

        if (bool.TryParse(value, out var enabled) && enabled)
        {
            throw Conflict(key, reason);
        }
    }

    /// <summary>The names under which the workload tells an AWS SDK to ignore endpoints, for the environment and .NET configuration.</summary>
    private string[] IgnoreEndpointSpellings() =>
    [
        .. Spellings(AwsSdkSettings.IgnoreConfiguredEndpointUrls),
        .. Variables.Keys.Where(static key => AwsSdkSettings.IsSameConfigurationKey(key, AwsSdkSettings.IgnoreConfiguredEndpointUrlsConfig)),
    ];

    /// <summary>The name itself or, where the process ignores case, every spelling of it that is present.</summary>
    private string[] Spellings(string name) => IgnoresKeyCase
        ? [.. Variables.Keys.Where(key => string.Equals(key, name, StringComparison.OrdinalIgnoreCase))]
        : [name];

    private async Task<bool> IsEmulatorAsync(string? endpoint, bool requireRootPath = false)
    {
        _emulatorUrl ??= await ResolveAsync(AwsConnectionSettings.EndpointUrl(emulator.Edge)).ConfigureAwait(false);

        try
        {
            return Uri.TryCreate(endpoint, UriKind.Absolute, out var left) && Uri.TryCreate(_emulatorUrl, UriKind.Absolute, out var right)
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

    /// <summary>Resolves a value the way the consumer sees it, on the network its own process runs in.</summary>
    private async Task<string?> ResolveAsync(object value) => value switch
    {
        string text => text,
        IValueProvider provider => await provider.GetValueAsync(new ValueProviderContext
        {
            ExecutionContext = context.ExecutionContext,
            Caller = context.Resource,
            Network = InheritsFromAppHost ? KnownNetworkIdentifiers.LocalhostNetwork : KnownNetworkIdentifiers.DefaultAspireContainerNetwork,
        }, context.CancellationToken).ConfigureAwait(false),
        _ => Convert.ToString(value, CultureInfo.InvariantCulture),
    };

    private DistributedApplicationException Conflict(string key, string reason, string remedy =
        "Remove the setting, or call WithAwsConnectionStyle(AwsConnectionStyle.Contained) to keep the workload away from the emulator and the real cloud.")
    {
        var connection = style is { } selected ? $"the {selected} connection style" : "its AWS local tool settings";
        return new DistributedApplicationException(
            $"Resource '{context.Resource.Name}' sets '{key}', which {reason}. The AWS cloud emulator '{emulator.Name}' auto-wires the " +
            $"workload with {connection}. {remedy}");
    }
}
