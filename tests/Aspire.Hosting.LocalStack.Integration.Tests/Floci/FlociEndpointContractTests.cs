using System.Diagnostics;
using System.Net.Sockets;
using System.Reflection;

namespace Aspire.Hosting.LocalStack.Integration.Tests.Floci;

[NotInParallel("IntegrationTests")]
public sealed class FlociEndpointContractTests
{
    private const string ConsumerImage = "curlimages/curl";
    private const string ConsumerTag = "8.23.0";
    private const string ConsumerDigest = "3fb7e13e5d179a845c97d78204f3f1064d1907037f26a3ebf91710571151fd93";
    private const string RoundTripOk = "floci-queue-roundtrip-ok";
    private const string ContainerLimitOk = "floci-container-limit-ok";

    /// <summary>
    /// Host caller: verifies AWS_ENDPOINT_URL and /_floci/info agree with the allocated host endpoint, then sends
    /// and receives a unique message directly against the returned QueueUrl.
    /// </summary>
    private const string HostProbe = """
        set -u
        [ "$AWS_ENDPOINT_URL" = "$1" ] || exit 120
        info=$(curl --disable --silent --fail --noproxy '*' --max-time 30 "$AWS_ENDPOINT_URL/_floci/info") || exit 121
        case "$info" in
          *"\"endpoint\":\"$1\""*) ;;
          *) exit 122 ;;
        esac
        sqs() {
          curl --disable --silent --fail --noproxy '*' --max-time 30 \
            --aws-sigv4 'aws:amz:us-east-1:sqs' --user 'test:test' \
            --data 'Version=2012-11-05' "$@"
        }
        queue_name="floci-host-$2"
        created=$(sqs "$AWS_ENDPOINT_URL" --data 'Action=CreateQueue' --data-urlencode "QueueName=$queue_name") || exit 123
        queue_url=$(printf '%s' "$created" | sed -n 's|.*<QueueUrl>\([^<]*\)</QueueUrl>.*|\1|p')
        case "$queue_url" in
          "$1"/*) ;;
          *) exit 124 ;;
        esac
        sqs "$queue_url" --data 'Action=SendMessage' --data-urlencode "QueueUrl=$queue_url" \
          --data-urlencode "MessageBody=host-msg-$2" >/dev/null || exit 125
        received=$(sqs "$queue_url" --data 'Action=ReceiveMessage' --data-urlencode "QueueUrl=$queue_url" \
          --data 'WaitTimeSeconds=5') || exit 126
        case "$received" in
          *"<Body>host-msg-$2</Body>"*) printf '%s\n' 'floci-queue-roundtrip-ok' ;;
          *) exit 127 ;;
        esac
        """;

    /// <summary>
    /// Container caller: pins Floci's single-base-URL limit. The container receives the container-network endpoint
    /// in AWS_ENDPOINT_URL, observes the host view in the returned QueueUrl (unreachable from inside the container),
    /// and completes a unique SQS round trip through its configured AWS_ENDPOINT_URL.
    /// </summary>
    private const string ContainerProbe = """
        set -u
        [ "$AWS_ENDPOINT_URL" = "$1" ] || exit 130
        sqs() {
          curl --disable --silent --fail --noproxy '*' --max-time 30 \
            --aws-sigv4 'aws:amz:us-east-1:sqs' --user 'test:test' \
            --data 'Version=2012-11-05' "$@"
        }
        queue_name="floci-container-$3"
        created=$(sqs "$AWS_ENDPOINT_URL" --data 'Action=CreateQueue' --data-urlencode "QueueName=$queue_name") || exit 131
        queue_url=$(printf '%s' "$created" | sed -n 's|.*<QueueUrl>\([^<]*\)</QueueUrl>.*|\1|p')
        case "$queue_url" in
          "$2"/*) ;;
          *) exit 132 ;;
        esac
        # Following the host-view QueueUrl directly from inside the container must fail to reach Floci.
        http_status=$(sqs "$queue_url" --data 'Action=ReceiveMessage' --data-urlencode "QueueUrl=$queue_url" \
          --data 'WaitTimeSeconds=0' --max-time 5 --output /dev/null --write-out '%{response_code}')
        case "$?/$http_status" in
          7/000|28/000) ;;
          *) exit 133 ;;
        esac
        sqs "$AWS_ENDPOINT_URL" --data 'Action=SendMessage' --data-urlencode "QueueUrl=$queue_url" \
          --data-urlencode "MessageBody=container-msg-$3" >/dev/null || exit 134
        received=$(sqs "$AWS_ENDPOINT_URL" --data 'Action=ReceiveMessage' --data-urlencode "QueueUrl=$queue_url" \
          --data 'WaitTimeSeconds=5') || exit 135
        case "$received" in
          *"<Body>container-msg-$3</Body>"*) printf '%s\n' 'floci-container-limit-ok' ;;
          *) exit 136 ;;
        esac
        """;

    [Test]
    [Timeout(240_000)]
    public async Task Host_And_Container_Compare_Endpoints_With_Returned_QueueUrl_And_Round_Trip(CancellationToken cancellationToken)
    {
        var directory = Directory.CreateTempSubdirectory("floci-endpoint-");
        try
        {
            await using var builder = await CreateFlociAppHostAsync(cancellationToken);
            var floci = builder.AddFlociForAws("floci", options => options.WithRegion("us-east-1").WithCredentials("test", "test"));
            var template = Path.Combine(directory.FullName, "ready.json");
            await File.WriteAllTextAsync(template, """
                {"Resources":{"Ready":{"Type":"AWS::SQS::Queue"}},"Outputs":{"Signal":{"Value":"ready"}}}
                """, cancellationToken);
            var seed = builder.AddAWSCloudFormationTemplate("floci-seed", template);

            var shell = OperatingSystem.IsWindows()
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Git", "bin", "bash.exe")
                : "/bin/sh";
            var hostMarker = Guid.NewGuid().ToString("N");
            var containerMarker = Guid.NewGuid().ToString("N");
            var hostEndpointExpr = floci.GetEndpoint("http");
            var hostNetworkEndpointExpr = new EndpointReference(floci.Resource, "http", KnownNetworkIdentifiers.LocalhostNetwork);
            var hostProbe = builder.AddExecutable("floci-host-probe", shell, directory.FullName, "-c", HostProbe, "--", hostEndpointExpr, hostMarker)
                .WaitFor(seed);

            var targetPort = floci.Resource.Annotations.OfType<EndpointAnnotation>().Single().TargetPort
                ?? throw new InvalidOperationException("The Floci endpoint has no container port.");
            var containerEndpoint = $"http://{floci.Resource.Name}.dev.internal:{targetPort}";
            var containerProbe = builder.AddContainer("floci-container-probe", ConsumerImage, ConsumerTag)
                .WithImageSHA256(ConsumerDigest)
                .WithEntrypoint("/bin/sh")
                .WithArgs("-c", ContainerProbe, "--", containerEndpoint, hostNetworkEndpointExpr, containerMarker)
                .WithReference(floci)
                .WaitFor(seed);

            await using var app = await builder.BuildAsync(cancellationToken);
            await app.StartAsync(cancellationToken);
            await app.ResourceNotifications.WaitForResourceHealthyAsync(floci.Resource.Name, cancellationToken);

            var hostEndpoint = app.GetEndpoint(floci.Resource.Name, "http");
            await Assert.That(hostEndpoint.Port).IsNotEqualTo(4566);
            await AssertProbeSucceededAsync(app, hostProbe.Resource, RoundTripOk, cancellationToken);
            await AssertProbeSucceededAsync(app, containerProbe.Resource, ContainerLimitOk, cancellationToken);

            using var egress = EmulatorEgressGuard.Allow(hostEndpoint);
            using var sqs = DataVolumePersistenceCheck.CreateSqsClient(hostEndpoint);
            var hostQueueName = $"floci-host-{hostMarker}";
            var hostQueue = await sqs.GetQueueUrlAsync(hostQueueName, cancellationToken);
            await Assert.That(hostQueue.QueueUrl).StartsWith(hostEndpoint.GetLeftPart(UriPartial.Authority) + "/");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Test]
    [Timeout(240_000)]
    public async Task Restart_With_A_Different_Allocated_Port_Updates_Floci_Base_Url_And_Queue_Url(CancellationToken cancellationToken)
    {
        var first = await RunSingleQueueCheckAsync(reservedPort: null, cancellationToken);
        await Assert.That(first.Endpoint.Port).IsNotEqualTo(4566);

        // Hold the first port open briefly so the second dynamic allocation is guaranteed to pick a different port.
        using var portBlocker = new TcpListener(IPAddress.Loopback, first.Endpoint.Port);
        portBlocker.Start();
        var second = await RunSingleQueueCheckAsync(first.Endpoint.Port, cancellationToken);

        await Assert.That(second.Endpoint.Port).IsNotEqualTo(4566);
        await Assert.That(second.Endpoint.Port).IsNotEqualTo(first.Endpoint.Port);
        await Assert.That(first.InfoEndpoint).IsEqualTo(first.Endpoint.GetLeftPart(UriPartial.Authority));
        await Assert.That(second.InfoEndpoint).IsEqualTo(second.Endpoint.GetLeftPart(UriPartial.Authority));
        await Assert.That(first.QueueUrl).StartsWith(first.Endpoint.GetLeftPart(UriPartial.Authority) + "/");
        await Assert.That(second.QueueUrl).StartsWith(second.Endpoint.GetLeftPart(UriPartial.Authority) + "/");
    }

    [Test]
    [Timeout(300_000)]
    public async Task Data_Volume_Survives_Container_Replacement(CancellationToken cancellationToken) =>
        await DataVolumePersistenceCheck.RunAsync(
            CreateFlociAppHostAsync,
            static (builder, name, volume) => builder.AddFlociForAws(
                    name, options => options.WithRegion("us-east-1").WithCredentials("test", "test"))
                .WithDataVolume(volume),
            "floci",
            new DataVolumeExpectation("/app/data", "FLOCI_STORAGE_MODE", "persistent"),
            cancellationToken);

    [Test]
    [Timeout(240_000)]
    public async Task JavaScript_Sdk_Uses_Configured_Endpoint_Over_Mismatched_QueueUrl(CancellationToken cancellationToken)
    {
        var nodePath = FindExecutable("node");
        var npmPath = FindExecutable(OperatingSystem.IsWindows() ? "npm.cmd" : "npm");

        if (nodePath is null || npmPath is null)
        {
            if (string.Equals(Environment.GetEnvironmentVariable("GITHUB_ACTIONS"), "true", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Node.js and npm are required on CI to run the JavaScript SQS SDK contract test.");
            }

            Skip.Test("Node.js or npm is not available on PATH; skipping JavaScript SQS SDK contract test.");
        }

        var fixturePath = typeof(FlociEndpointContractTests).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(static attribute => attribute.Key == "SqsJsSdkFixturePath")
            .Value ?? throw new InvalidOperationException("SqsJsSdkFixturePath assembly metadata is missing.");
        var directory = Directory.CreateTempSubdirectory("floci-js-sdk-");
        try
        {
            foreach (var file in new[] { "package.json", "package-lock.json", "probe.mjs" })
            {
                File.Copy(Path.Combine(fixturePath, file), Path.Combine(directory.FullName, file));
            }

            var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
            var installEnvironment = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["PATH"] = path,
                ["npm_config_cache"] = Path.Combine(directory.FullName, "npm-cache"),
            };
            string[] installArguments = ["ci", "--ignore-scripts", "--no-audit", "--no-fund"];

            if (OperatingSystem.IsWindows())
            {
                var systemDirectory = Environment.SystemDirectory;
                installEnvironment["SystemRoot"] = Path.GetDirectoryName(systemDirectory)
                    ?? throw new InvalidOperationException("Could not locate the Windows system root.");
                var installTemp = directory.CreateSubdirectory("npm-temp").FullName;
                installEnvironment["TEMP"] = installTemp;
                installEnvironment["TMP"] = installTemp;
                await RunProcessAsync(Path.Combine(systemDirectory, "cmd.exe"), ["/d", "/c", "npm.cmd", .. installArguments],
                    directory.FullName, installEnvironment, cancellationToken);
            }
            else
            {
                await RunProcessAsync(npmPath, installArguments, directory.FullName, installEnvironment, cancellationToken);
            }

            await using var builder = await CreateFlociAppHostAsync(cancellationToken);
            var floci = builder.AddFlociForAws("floci-js", options => options.WithRegion("us-east-1").WithCredentials("test", "test"));
            await using var app = await builder.BuildAsync(cancellationToken);
            await app.StartAsync(cancellationToken);
            await app.ResourceNotifications.WaitForResourceHealthyAsync(floci.Resource.Name, cancellationToken);

            var endpoint = app.GetEndpoint(floci.Resource.Name, "http");
            var authority = endpoint.GetLeftPart(UriPartial.Authority);
            var env = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["PATH"] = path,
                ["FLOCI_ENDPOINT"] = authority,
                ["PROBE_MARKER"] = Guid.NewGuid().ToString("N"),
            };
            var output = await RunProcessAsync(nodePath, ["probe.mjs"], directory.FullName, env, cancellationToken);
            // One CreateQueue, plus SendMessage and ReceiveMessage for each client.
            await Assert.That(output.Trim()).IsEqualTo($"floci-js-sdk-ok:{endpoint.Authority}:5");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static string? FindExecutable(string name)
    {
        var pathEnv = Environment.GetEnvironmentVariable("PATH");

        if (string.IsNullOrEmpty(pathEnv))
        {
            return null;
        }

        foreach (var entry in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(entry, name);

            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    private static async Task<string> RunProcessAsync(
        string fileName,
        string[] arguments,
        string workingDirectory,
        IReadOnlyDictionary<string, string> environment,
        CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo(fileName)
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        // The trusted integration profile can carry a LocalStack activation token.
        startInfo.Environment.Clear();
        foreach (var (key, value) in environment)
        {
            startInfo.Environment[key] = value;
        }

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException($"Failed to start '{fileName}'.");
        var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        try
        {
            await process.WaitForExitAsync(cancellationToken);

            if (process.ExitCode != 0)
            {
                throw new InvalidOperationException(
                    $"Command '{fileName} {string.Join(' ', arguments)}' exited with code {process.ExitCode}.\n{await stderrTask}");
            }

            return await stdoutTask;
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None);
            }

            await Task.WhenAll(stdoutTask, stderrTask);
        }
    }

    private static async Task<QueueCheck> RunSingleQueueCheckAsync(
        int? reservedPort, CancellationToken cancellationToken)
    {
        await using var builder = await CreateFlociAppHostAsync(cancellationToken);
        var floci = builder.AddFlociForAws("floci-restart", options => options.WithRegion("us-east-1").WithCredentials("test", "test"));
        await using var app = await builder.BuildAsync(cancellationToken);
        await app.StartAsync(cancellationToken);
        await app.ResourceNotifications.WaitForResourceHealthyAsync(floci.Resource.Name, cancellationToken);

        var endpoint = app.GetEndpoint(floci.Resource.Name, "http");

        if (reservedPort is int blocked)
        {
            await Assert.That(endpoint.Port).IsNotEqualTo(blocked);
        }

        using var http = new HttpClient();
        var info = await http.GetFromJsonAsync<JsonNode>(new Uri(endpoint, "/_floci/info"), cancellationToken);
        var infoEndpoint = info?["endpoint"]?.GetValue<string>()
            ?? throw new InvalidOperationException("Floci /_floci/info did not report an endpoint.");

        using var egress = EmulatorEgressGuard.Allow(endpoint);
        using var sqs = DataVolumePersistenceCheck.CreateSqsClient(endpoint);
        var created = await sqs.CreateQueueAsync(new CreateQueueRequest { QueueName = "restart-q-" + Guid.NewGuid().ToString("N")[..12] }, cancellationToken);
        return new QueueCheck(endpoint, infoEndpoint, created.QueueUrl);
    }

    private static async Task<IDistributedApplicationTestingBuilder> CreateFlociAppHostAsync(CancellationToken cancellationToken)
    {
        var builder = await DistributedApplicationTestingBuilder.CreateAsync<Projects.Aspire_Hosting_LocalStack_Integration_AppHost>(
            ["Aspire:Hosting:LocalStack:Enabled=false", "Aspire:Hosting:Floci:Aws:Enabled=true"],
            cancellationToken);
        builder.Configuration["DcpPublisher:RandomizePorts"] = "false";
        return builder;
    }

    private static async Task AssertProbeSucceededAsync(
        DistributedApplication app, IResource probe, string sentinel, CancellationToken cancellationToken)
    {
        var result = await app.ResourceNotifications.WaitForResourceAsync(
            probe.Name,
            update => KnownResourceStates.TerminalStates.Contains(update.Snapshot.State?.Text ?? string.Empty, StringComparer.Ordinal),
            cancellationToken);
        var exitCode = result.Snapshot.ExitCode ?? -1;
        await Assert.That(exitCode).IsEqualTo(0);

        var logs = app.Services.GetRequiredService<ResourceLoggerService>();
        await foreach (var batch in logs.GetAllAsync(probe).WithCancellation(cancellationToken))
        {
            if (batch.Any(line => line.Content.Contains(sentinel, StringComparison.Ordinal)))
            {
                return;
            }
        }

        throw new InvalidOperationException($"Probe '{probe.Name}' exited 0 without reporting '{sentinel}'.");
    }

    private sealed record QueueCheck(Uri Endpoint, string InfoEndpoint, string QueueUrl);
}
