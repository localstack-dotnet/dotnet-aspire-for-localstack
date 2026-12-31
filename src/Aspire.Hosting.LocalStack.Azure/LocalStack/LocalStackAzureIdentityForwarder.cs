using System.Globalization;
using System.Text.RegularExpressions;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.LocalStack.Azure.Bridge;

namespace Aspire.Hosting.LocalStack.Azure.LocalStack;

/// <summary>
/// LocalStack gives out managed identity tokens only when the request is addressed to 169.254.169.254, which no app on the machine can reach.
/// A script in its container passes the request of the app on with that address. The token is LocalStack's own. The script also says which
/// address the container has, because an app in another container needs it for the storage names.
/// </summary>
internal static partial class LocalStackAzureIdentityForwarder
{
    internal const string EndpointName = "identity";
    private const int Port = 4580;

    /// <summary>LocalStack runs the scripts of this folder while it starts.</summary>
    private const string Folder = "/etc/localstack/init/start.d";

    private const string Script = """
        #!/bin/sh
        nohup python3 - > /tmp/aspire-identity.log 2>&1 <<'PYTHON' &
        import http.server, socket, urllib.error, urllib.parse, urllib.request

        # A precaution: LocalStack excludes its own machine from a proxy before it runs this. A request for a token must not depend on that.
        local = urllib.request.build_opener(urllib.request.ProxyHandler({}))

        class Forwarder(http.server.BaseHTTPRequestHandler):
            def do_GET(self):
                url = urllib.parse.urlsplit(self.path)
                if url.path == "/address":
                    self.answer(200, socket.gethostbyname(url.query).encode())
                    return
                url = "http://127.0.0.1:4566/metadata/identity/oauth2/token?" + url.query
                request = urllib.request.Request(url, headers={"Host": "169.254.169.254", "Metadata": "true"})
                try:
                    answer = local.open(request)
                except urllib.error.HTTPError as error:
                    answer = error
                self.answer(answer.status, answer.read())

            def answer(self, status, body):
                self.send_response(status)
                self.send_header("Content-Type", "application/json")
                self.send_header("Content-Length", str(len(body)))
                self.end_headers()
                self.wfile.write(body)

        http.server.ThreadingHTTPServer(("", 4580), Forwarder).serve_forever()
        PYTHON
        """;

    internal static void Add(IResourceBuilder<LocalStackAzureResource> emulator) => emulator
        .WithHttpEndpoint(targetPort: Port, name: EndpointName)
        .WithUrlForEndpoint(EndpointName, static url => url.DisplayLocation = UrlDisplayLocation.DetailsOnly)
        .WithContainerFiles(Folder,
        [
            new ContainerFile
            {
                Name = "aspire-identity.sh",
                Contents = Script.ReplaceLineEndings("\n"),
                Mode = UnixFileMode.UserRead | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
                    | UnixFileMode.OtherRead | UnixFileMode.OtherExecute,
            },
        ]);

    /// <summary>
    /// The storage names point to the machine itself, and in a container that is the container. So the container gets an entry of its own for
    /// each name that the deployment gave out. LocalStack can have another address after a restart, so this asks at every start of the app.
    /// </summary>
    internal static async Task AddHostEntriesAsync(ContainerRuntimeArgsCallbackContext context, IResource app, LocalStackAzureResource emulator)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var deployed in AzureWorkloadAutoWire.FindReferencedDeployments(app))
        {
            await deployed.ProvisioningTaskCompletionSource!.Task.WaitAsync(context.CancellationToken).ConfigureAwait(false);
            names.UnionWith(deployed.Outputs.Values.SelectMany(static output => HostNames().Matches(output?.ToString() ?? string.Empty)).Select(static name => name.Value));
        }

        if (names.Count == 0)
        {
            return;
        }

        // The container can be in several networks. This name exists only in the one that Aspire gives to all containers.
        using var handler = new SocketsHttpHandler { UseProxy = false };
        using var client = new HttpClient(handler);
        var port = new EndpointReference(emulator, EndpointName).Port;
        var address = await client.GetStringAsync(
            new Uri(string.Create(CultureInfo.InvariantCulture, $"http://127.0.0.1:{port}/address?{emulator.Name}.dev.internal")), context.CancellationToken).ConfigureAwait(false);
        foreach (var name in names)
        {
            context.Args.Add("--add-host");
            context.Args.Add($"{name}:{address}");
        }
    }

    /// <summary>An output is an address, a connection string or JSON, so a name can stand anywhere in it.</summary>
    [GeneratedRegex(@"(?<=://)[a-z0-9.-]+\.localhost\.localstack\.cloud", RegexOptions.None, matchTimeoutMilliseconds: Timeout.Infinite)]
    private static partial Regex HostNames();
}
