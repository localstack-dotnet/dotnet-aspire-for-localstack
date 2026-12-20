using System.Runtime.CompilerServices;
using Amazon.Runtime;
using Amazon.Runtime.Internal;

namespace Aspire.Hosting.LocalStack.Integration.Tests.TestInfrastructure;

/// <summary>
/// Stops every AWS SDK request in this process that would leave the test emulators, right before the SDK's HTTP handler sends
/// it. Direct requests may go to loopback or to a registered emulator. A proxied request needs a registered emulator as
/// its first hop. Anything else throws <see cref="EgressBlockedException"/> before any network I/O.
/// </summary>
/// <remarks>
/// <para>
/// The guard registers through the SDK's public <see cref="RuntimePipelineCustomizerRegistry"/>, which every
/// <see cref="AmazonServiceClient"/> applies to the pipeline it builds, so no scenario can create an unguarded client in this
/// process, including the clients that the AWS hosting integration creates inside the AppHost. A separate process, such as a
/// workload that the AppHost starts, links this file and installs the guard itself.
/// </para>
/// <para>
/// The SDK uses <see cref="IClientConfig.GetWebProxy"/> when set and the .NET default proxy otherwise. Set the proxy before
/// the first request; the guard refuses to send with a replacement proxy. The guard disables automatic redirects in that
/// transport so a redirect can only return through the pipeline. Only explicitly admitted offline stubs may replace the
/// transport with a custom <see cref="IClientConfig.HttpClientFactory"/>.
/// </para>
/// </remarks>
internal sealed class EmulatorEgressGuard
{
    private const string CustomizerName = "Aspire.Hosting.LocalStack.Integration.Tests.EmulatorEgressGuard";

    private static readonly Lock RegistrationLock = new();
    private static readonly Dictionary<EndpointKey, int> Emulators = [];
    private static readonly ConditionalWeakTable<HttpClientFactory, object> OfflineStubs = [];
    private static readonly ConditionalWeakTable<ClientConfig, Lock> ProxyInstallLocks = [];

    private readonly Lock _transportLock = new();
    private TransportBinding? _transport;

    /// <summary>Registers the guard for every SDK client that this process creates from now on.</summary>
    internal static void Install()
    {
        RuntimePipelineCustomizerRegistry.Instance.Deregister(CustomizerName);
        RuntimePipelineCustomizerRegistry.Instance.Register(new Customizer());
    }

    /// <summary>Allows requests to or through this emulator until the last owner releases its registration.</summary>
    internal static IDisposable Allow(Uri endpoint)
    {
        ArgumentNullException.ThrowIfNull(endpoint);

        var key = Key(endpoint);
        lock (RegistrationLock)
        {
            Emulators[key] = Emulators.GetValueOrDefault(key) + 1;
        }

        return new Registration(key);
    }

    /// <summary>Admits this factory instance as a test stub whose handler performs no network I/O.</summary>
    internal static void AllowOfflineStub(HttpClientFactory factory) => OfflineStubs.GetValue(factory, static _ => new object());

    /// <summary>Decides one request without sending it.</summary>
    /// <exception cref="EgressBlockedException">The guard cannot show that the transport first reaches an allowed endpoint.</exception>
    internal void Check(IRequestContext requestContext)
    {
        ArgumentNullException.ThrowIfNull(requestContext);

        var target = AmazonServiceClient.ComposeUrl(requestContext.Request);
        var proxy = BindTransport(requestContext, target);
        if (proxy is not null && !proxy.IsBypassed(target) && proxy.GetProxy(target) is { } firstHop)
        {
            if (IsEmulator(firstHop))
            {
                return;
            }

            throw Blocked(requestContext, target, "uses a proxy that is not a registered emulator");
        }

        if (!IsLoopback(target.Host) && !IsEmulator(target))
        {
            throw Blocked(requestContext, target, "has no loopback or registered emulator endpoint");
        }
    }

    private System.Net.IWebProxy? BindTransport(IRequestContext context, Uri target)
    {
        var config = context.ClientConfig;
        lock (_transportLock)
        {
            var factory = config.HttpClientFactory;
            if (_transport is not null && !ReferenceEquals(_transport.Factory, factory))
            {
                throw Blocked(context, target, "uses a different HttpClientFactory after the first request");
            }

            if (factory is not null)
            {
                if (!OfflineStubs.TryGetValue(factory, out _))
                {
                    throw Blocked(context, target, "uses an unknown HttpClientFactory");
                }

                _transport ??= new TransportBinding(factory, null);
                return null;
            }

            if (config is not ClientConfig sdkConfig)
            {
                throw Blocked(context, target, "uses an unknown SDK client configuration");
            }

            // A bound pipeline only compares the config's proxy with its binding; the shared lock is for first binding.
            if (_transport is not null)
            {
                if (!ReferenceEquals(_transport.Proxy, sdkConfig.GetWebProxy()))
                {
                    throw Blocked(context, target, "uses a proxy changed after the first request; create a new client");
                }

                sdkConfig.AllowAutoRedirect = false;
                return _transport.Proxy;
            }

            // Pipelines that share a config must pin the same default proxy before the SDK caches it in the transport.
            lock (ProxyInstallLocks.GetValue(sdkConfig, static _ => new Lock()))
            {
                var proxy = sdkConfig.GetWebProxy();
                if (proxy is null)
                {
                    proxy = new PinnedDefaultProxy(HttpClient.DefaultProxy);
                    sdkConfig.SetWebProxy(proxy);
                }

                sdkConfig.AllowAutoRedirect = false;
                _transport = new TransportBinding(null, proxy);
                return proxy;
            }
        }
    }

    private static EgressBlockedException Blocked(IRequestContext context, Uri target, string reason) =>
        new($"Egress guard: the {context.ClientConfig.ServiceId} client's {context.RequestName} request to "
            + $"{target.Host}:{target.Port.ToString(System.Globalization.CultureInfo.InvariantCulture)} {reason}. "
            + "It was stopped before any network I/O.");

    private static bool IsLoopback(string host) =>
        string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)
        || (System.Net.IPAddress.TryParse(host.Trim('[', ']'), out var address) && System.Net.IPAddress.IsLoopback(address));

    private static bool IsEmulator(Uri endpoint)
    {
        var key = Key(endpoint);
        lock (RegistrationLock)
        {
            return Emulators.ContainsKey(key);
        }
    }

    private static EndpointKey Key(Uri endpoint) => new(endpoint.Scheme, endpoint.IdnHost.ToLowerInvariant(), endpoint.Port);

    private readonly record struct EndpointKey(string Scheme, string Host, int Port);

    private sealed record TransportBinding(HttpClientFactory? Factory, System.Net.IWebProxy? Proxy);

    private sealed class Registration(EndpointKey key) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            lock (RegistrationLock)
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                var remaining = Emulators[key] - 1;
                if (remaining == 0)
                {
                    Emulators.Remove(key);
                }
                else
                {
                    Emulators[key] = remaining;
                }
            }
        }
    }

    private sealed class PinnedDefaultProxy(System.Net.IWebProxy proxy) : System.Net.IWebProxy
    {
        public System.Net.ICredentials? Credentials { get; set; } = proxy.Credentials;

        public bool IsBypassed(Uri host) => proxy.IsBypassed(host);

        public Uri? GetProxy(Uri destination)
        {
            var firstHop = proxy.GetProxy(destination);
            return firstHop == destination ? null : firstHop;
        }
    }

    private sealed class Customizer : IRuntimePipelineCustomizer
    {
        public string UniqueName => CustomizerName;

        /// <summary>Adds the handler directly before the transport, after the endpoint is resolved and the request is signed.</summary>
        public void Customize(Type type, RuntimePipeline pipeline) =>
            pipeline.AddHandlerBefore<HttpHandler<HttpContent>>(new GuardHandler());
    }

    private sealed class GuardHandler : PipelineHandler
    {
        private readonly EmulatorEgressGuard _guard = new();

        public override void InvokeSync(IExecutionContext executionContext)
        {
            ArgumentNullException.ThrowIfNull(executionContext);

            _guard.Check(executionContext.RequestContext);
            base.InvokeSync(executionContext);
        }

        public override Task<T> InvokeAsync<T>(IExecutionContext executionContext)
        {
            ArgumentNullException.ThrowIfNull(executionContext);

            _guard.Check(executionContext.RequestContext);
            return base.InvokeAsync<T>(executionContext);
        }
    }
}
