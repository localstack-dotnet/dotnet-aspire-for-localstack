using System.Collections.Immutable;
using System.Globalization;
using System.Runtime.InteropServices;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.LocalStack.Aws.Annotations;

namespace Aspire.Hosting.LocalStack.Aws;

/// <summary>
/// Rejects what would take a workload to real AWS: credentials or a mounted folder with them on a container that is not wired, and an address
/// of real AWS in the model or, for a program on the machine, in the environment of the AppHost.
/// </summary>
/// <param name="readAppHostEndpoints">Reads the addresses in the environment of the AppHost.</param>
internal sealed class AwsWorkloadInspection(Func<ImmutableArray<AwsWorkloadInspection.AppHostEndpoint>>? readAppHostEndpoints = null)
{
    private static readonly StringComparison NativeEnvironmentComparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private readonly Lazy<ImmutableArray<AppHostEndpoint>> _appHostEndpoints = new(readAppHostEndpoints ?? ReadAppHostEndpoints);

    /// <summary>Reads the addresses once for all workloads, unless one was inspected already.</summary>
    internal void CaptureInheritedEndpoints() => _ = _appHostEndpoints.Value;

    private static OSPlatform CurrentPlatform
    {
        get
        {
            var unixPlatform = OperatingSystem.IsMacOS() ? OSPlatform.OSX : OSPlatform.Linux;
            return OperatingSystem.IsWindows() ? OSPlatform.Windows : unixPlatform;
        }
    }

    internal static void CheckMounts(IEnumerable<IResource> resources) => CheckMounts(resources, CurrentPlatform);

    internal static void CheckMounts(IEnumerable<IResource> resources, OSPlatform platform)
    {
        var resource = resources.FirstOrDefault(resource =>
            resource is not IAwsEmulatorBackend && IsContainerWithoutAutoWire(resource)
            && resource.Annotations.OfType<ContainerMountAnnotation>()
                .Any(mount => MountsCredentialsDirectory(mount, platform)));

        if (resource is not null)
        {
            throw new DistributedApplicationException(
                $"Container '{resource.Name}' mounts a '{AwsSdkSettings.CredentialsDirectoryName}' path without an AWS connection style. " +
                "Remove the mount and select an AWS connection style if the container needs the emulator.");
        }
    }

    private static bool IsContainerWithoutAutoWire(IResource resource) =>
        resource.IsContainer() && !resource.HasAnnotationOfType<AwsAutoWiredAnnotation>();

    private static bool MountsCredentialsDirectory(ContainerMountAnnotation mount, OSPlatform platform)
    {
        if (HasCredentialsDirectorySegment(mount.Target, "/", StringComparison.Ordinal))
        {
            return true;
        }

        if (mount.Type == ContainerMountType.Volume)
        {
            return string.Equals(mount.Source, AwsSdkSettings.CredentialsDirectoryName, StringComparison.Ordinal);
        }

        var comparison = platform == OSPlatform.Windows || platform == OSPlatform.OSX
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        return HasCredentialsDirectorySegment(mount.Source, platform == OSPlatform.Windows ? "/\\" : "/", comparison);
    }

    private static bool HasCredentialsDirectorySegment(string? path, string separators, StringComparison comparison)
    {
        var span = path.AsSpan();
        foreach (var segment in span.SplitAny(separators))
        {
            if (span[segment].Equals(AwsSdkSettings.CredentialsDirectoryName, comparison))
            {
                return true;
            }
        }

        return false;
    }

    internal void CheckEnvironment(EnvironmentCallbackContext context)
    {
        var resource = context.Resource;
        var variables = context.EnvironmentVariables;
        // Read before the other checks, so that the first evaluation of a program fixes the addresses for all, also when it is rejected.
        var inherited = resource is ProjectResource or ExecutableResource ? _appHostEndpoints.Value : [];

        if (IsContainerWithoutAutoWire(resource) && FindCredentialKey(variables.Keys) is { } credentialKey)
        {
            throw new DistributedApplicationException(
                $"Container '{resource.Name}' sets '{credentialKey}' without an AWS connection style. " +
                "Remove the setting and select an AWS connection style if the container needs the emulator.");
        }

        foreach (var (key, value) in variables)
        {
            if (IsEndpointKey(key) && IsRealAwsHost(LiteralEndpoint(value)))
            {
                throw new DistributedApplicationException(
                    $"Resource '{resource.Name}' sets '{key}' to a real AWS endpoint while the emulator is enabled. " +
                    "Remove the setting or use a local endpoint.");
            }
        }

        CheckInheritedEndpoints(resource, variables, inherited);
    }

    private static string? FindCredentialKey(IEnumerable<string> keys) =>
        keys.FirstOrDefault(key => AwsProfileEnvironment.IsConfigurationKey(key)
            || AwsSdkSettings.BringsAnIdentity(key, NativeEnvironmentComparison)
            || AwsSdkSettings.CredentialAndProfileKeys.Contains(key, StringComparer.FromComparison(NativeEnvironmentComparison)));

    private static void CheckInheritedEndpoints(IResource resource, IReadOnlyDictionary<string, object> modelVariables,
        ImmutableArray<AppHostEndpoint> appHostEndpoints)
    {
        foreach (var (key, isRealAwsHost) in appHostEndpoints)
        {
            if (isRealAwsHost && !modelVariables.Any(variable =>
                    string.Equals(variable.Key, key, NativeEnvironmentComparison) && CanOverrideInheritedEndpoint(variable.Value)))
            {
                throw new DistributedApplicationException(
                    $"Resource '{resource.Name}' inherits '{key}' from the AppHost environment and it points to a real AWS endpoint while the emulator is enabled. " +
                    "To run locally, unset it in the AppHost environment or set the key in the AppHost model.");
            }
        }
    }

    private static bool CanOverrideInheritedEndpoint(object? value) =>
        // Aspire drops null, including the result of an empty literal expression, but keeps an empty string.
        // Do not resolve deferred values here.
        value is not (null or ReferenceExpression { IsConditional: false, ValueProviders.Count: 0, Format.Length: 0 });

    private static Uri? LiteralEndpoint(object value) => value switch
    {
        Uri { IsAbsoluteUri: true, HostNameType: UriHostNameType.Dns } uri => uri,
        Uri uri => ParseEndpoint(uri.ToString()),
        string text => ParseEndpoint(text),
        ReferenceExpression { IsConditional: false, ValueProviders.Count: 0 } expression =>
            ParseEndpoint(string.Format(CultureInfo.InvariantCulture, expression.Format, Array.Empty<object>())),
        _ => null,
    };

    private static bool IsEndpointKey(string key) =>
        AwsConnectionSettings.IsEndpointKey(key, NativeEnvironmentComparison)
        || AwsSdkSettings.IsSameConfigurationKey(key, AwsSdkSettings.ServiceUrlConfig);

    private static ImmutableArray<AppHostEndpoint> ReadAppHostEndpoints()
    {
        var endpoints = ImmutableArray.CreateBuilder<AppHostEndpoint>();
        var environment = Environment.GetEnvironmentVariables();
        foreach (string key in environment.Keys)
        {
            if (IsEndpointKey(key) && environment[key] is string endpoint)
            {
                endpoints.Add(new(key, IsRealAwsHost(ParseEndpoint(endpoint))));
            }
        }

        return endpoints.ToImmutable();
    }

    internal readonly record struct AppHostEndpoint(string Key, bool PointsToRealAws);

    private static Uri? ParseEndpoint(string value)
    {
        if (Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.HostNameType == UriHostNameType.Dns)
        {
            return uri;
        }

        // A host with a port can initially parse as an absolute URI with a scheme but no host.
        if (value.Length == 0 || value[^1] == ':' || value.AsSpan().ContainsAny("/\\?#@") || value.Any(char.IsWhiteSpace))
        {
            return null;
        }

        return Uri.TryCreate("http://" + value, UriKind.Absolute, out uri) ? uri : null;
    }

    private static bool IsRealAwsHost(Uri? uri)
    {
        if (uri is null || !uri.IsAbsoluteUri || uri.HostNameType != UriHostNameType.Dns)
        {
            return false;
        }

        string host;
        try
        {
            host = uri.IdnHost.TrimEnd('.');
        }
        catch (UriFormatException)
        {
            // A URI can parse successfully before IDN conversion rejects its host.
            return false;
        }

        return AwsSdkSettings.RealAwsHostSuffixes.Any(suffix =>
            string.Equals(host, suffix, StringComparison.OrdinalIgnoreCase) || host.EndsWith("." + suffix, StringComparison.OrdinalIgnoreCase));
    }
}
