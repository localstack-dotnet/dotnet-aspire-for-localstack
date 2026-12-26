using System.Diagnostics;
using System.Net.Sockets;
using System.Threading.Channels;
using Amazon;
using Amazon.Runtime;
using Amazon.SecurityToken;
using Amazon.SecurityToken.Model;
using Aspire.Hosting.AWS.Lambda;
using Aspire.Hosting.Eventing;
using Aspire.Hosting.Lifecycle;
using Aspire.Hosting.LocalStack.Unit.Tests.Aws.Cdk;
using Microsoft.Extensions.Logging;
using TUnit.Assertions.Enums;

namespace Aspire.Hosting.LocalStack.Unit.Tests.Aws;

/// <summary>
/// Aspire.Hosting.AWS asks STS who the developer is, with the developer's own profile. The AWS SDK reads the profile files once in a
/// process, so a process of its own starts the AppHosts, with made-up profiles and a proxy that writes down which hosts are asked.
/// </summary>
public sealed class AwsProfileCheckTests
{
    internal const string Command = "--start-beside-profiles";
    private const string Profile = "developer";
    private static readonly RegionEndpoint RegionBesideEmulator = RegionEndpoint.USEast1;
    private static readonly RegionEndpoint RegionOfOwnClient = RegionEndpoint.EUNorth1;
    private static readonly RegionEndpoint RegionWithoutEmulator = RegionEndpoint.EUWest1;

    [Test]
    [Arguments("localstack")]
    [Arguments("floci")]
    public async Task With_An_Emulator_Only_A_Client_With_Its_Own_Credentials_Asks_Real_Sts(string emulator)
    {
        var directory = Directory.CreateTempSubdirectory("aws-profile-check-");
        using var proxy = new TcpListener(IPAddress.Loopback, 0);
        proxy.Start();
        try
        {
            var config = Path.Combine(directory.FullName, "config");
            var credentials = Path.Combine(directory.FullName, "credentials");
            await File.WriteAllTextAsync(config, $"[default]\nregion = us-west-2\n[profile {Profile}]\nregion = us-west-2\n");
            const string keys = "aws_access_key_id = made-up\naws_secret_access_key = made-up\n";
            await File.WriteAllTextAsync(credentials, $"[default]\n{keys}[{Profile}]\n{keys}");
            var start = CdkBootstrapProvisioningProcess.CreateStartInfo(Command);
            start.ArgumentList.Add(emulator);
            start.Environment["AWS_CONFIG_FILE"] = config;
            start.Environment["AWS_SHARED_CREDENTIALS_FILE"] = credentials;
            start.Environment["AWS_MAX_ATTEMPTS"] = "1";
            start.Environment["HTTPS_PROXY"] = $"http://{proxy.LocalEndpoint}";
            start.Environment["HOME"] = start.Environment["USERPROFILE"] = directory.FullName;
            start.Environment["TMPDIR"] = start.Environment["TEMP"] = start.Environment["TMP"] = directory.FullName;

            var askedHosts = await RunAsync(start, proxy);

            // Each check has a region of its own. The one of the default profile is us-west-2.
            await Assert.That(askedHosts).IsEquivalentTo([StsIn(RegionOfOwnClient), StsIn(RegionWithoutEmulator)], CollectionOrdering.Any);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    internal static async Task<int> StartInChildAsync(string emulator)
    {
        using var log = new CheckLog();
        var local = AwsBridgeTests.CreateRunBuilder();

        // This callback runs before the ones of the emulator.
        var early = local.AddExecutable("early", "not-run", ".").WithReference(local.AddAWSSDKConfig().WithProfile(Profile).WithRegion(RegionEndpoint.USEast2));
        var earlyLog = log.CreateLogger(early.Resource.Name);
        local.Eventing.Subscribe<BeforeStartEvent>((_, _) => PrepareAsync(local, early.Resource, earlyLog));
        var localConfig = local.AddAWSSDKConfig().WithProfile(Profile).WithRegion(RegionBesideEmulator);
        var localProgram = local.AddExecutable("program", "not-run", ".").WithReference(localConfig);

        if (emulator == "floci")
        {
            local.AddFlociForAws("emulator");
            local.AddAWSLambdaServiceEmulator(new LambdaEmulatorOptions { DisableAutoInstall = true });
            local.AddAWSLambdaFunction<FunctionProject>("function", "Function").WithReference(localConfig);
        }
        else
        {
            local.AddLocalStack("emulator").WithLegacyRuntime();
            localProgram.WithReference(local.AddAWSCloudFormationTemplate("template", "not-read.template").WithReference(localConfig));
        }

        // An AppHost that never starts must not count.
        var neverStarted = AwsBridgeTests.CreateRunBuilder();
        neverStarted.AddLocalStack("emulator").WithLegacyRuntime();
        await neverStarted.Build().DisposeAsync();

        // One check of the default profile when the AppHost starts, and one of the named profile for each program.
        await StartAsync(local, localProgram.Resource, log, async () =>
        {
            await log.ExpectAsync("validated for account: 000000000000", count: 3);
            await AskWithOwnCredentialsAsync();
        });

        // The AWS package remembers a checked pair of profile and region for the whole process, so this one has another region.
        var real = AwsBridgeTests.CreateRunBuilder();
        var realConfig = real.AddAWSSDKConfig().WithProfile(Profile).WithRegion(RegionWithoutEmulator);
        await StartAsync(real, real.AddExecutable("program", "not-run", ".").WithReference(realConfig).Resource, log, () => log.ExpectAsync("Failed to connect to AWS", count: 1));
        return 0;
    }

    /// <summary>Runs what runs before the first container, with the handlers of the AWS package, and then prepares the program as Aspire does for its start.</summary>
    private static async Task StartAsync(IDistributedApplicationBuilder builder, ExecutableResource program, CheckLog log, Func<Task> check)
    {
        // The child has a home folder of its own, without a developer certificate for the dashboard.
        builder.Configuration["ASPIRE_ALLOW_UNSECURED_TRANSPORT"] = "true";
        builder.Configuration["Aspire:Store:Path"] = Path.GetTempPath();
        builder.Services.AddSingleton<ILoggerFactory>(log);
        await using var app = builder.Build();
        var eventing = app.Services.GetRequiredService<IDistributedApplicationEventing>();
        foreach (var subscriber in app.Services.GetServices<IDistributedApplicationEventingSubscriber>().Where(static subscriber => subscriber.GetType().Assembly == typeof(IAWSResource).Assembly))
        {
            await subscriber.SubscribeAsync(eventing, builder.ExecutionContext, CancellationToken.None);
        }

        await AwsBridgeTests.PublishBeforeStartAsync(app);
        await PrepareAsync(builder, program, log.CreateLogger(program.Name));
        await check();
    }

    private static async Task PrepareAsync(IDistributedApplicationBuilder builder, ExecutableResource program, ILogger log)
    {
        var context = new EnvironmentCallbackContext(builder.ExecutionContext, program) { Logger = log };
        foreach (var annotation in program.Annotations.OfType<EnvironmentCallbackAnnotation>().ToArray())
        {
            await annotation.Callback(context);
        }
    }

    /// <summary>The proxy refuses the request. Only the fact that it was sent counts.</summary>
    private static async Task AskWithOwnCredentialsAsync()
    {
        using var client = new AmazonSecurityTokenServiceClient(new AmazonSecurityTokenServiceConfig
        {
            DefaultAWSCredentials = new BasicAWSCredentials("made-up", "made-up"),
            RegionEndpoint = RegionOfOwnClient,
        });
        Task request = client.GetCallerIdentityAsync(new GetCallerIdentityRequest());
        await request.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    private static string StsIn(RegionEndpoint region) => $"sts.{region.SystemName}.amazonaws.com:443";

    private static async Task<IReadOnlyCollection<string>> RunAsync(ProcessStartInfo start, TcpListener proxy)
    {
        using var ended = new CancellationTokenSource();
        var askedHosts = ReadAskedHostsAsync(proxy, ended.Token);
        var exitCode = await CdkBootstrapProvisioningProcess.RunToExitAsync(start, TimeSpan.FromSeconds(90));
        await ended.CancelAsync();

        await Assert.That(exitCode).IsEqualTo(0);
        return await askedHosts;
    }

    private static async Task<IReadOnlyCollection<string>> ReadAskedHostsAsync(TcpListener proxy, CancellationToken cancellationToken)
    {
        HashSet<string> hosts = [with(StringComparer.Ordinal)];
        try
        {
            while (true)
            {
                using var client = await proxy.AcceptTcpClientAsync(cancellationToken);
                using var reader = new StreamReader(client.GetStream());
                var request = await reader.ReadLineAsync(cancellationToken);
                hosts.Add(request?.Split(' ') is ["CONNECT", var host, ..] ? host : $"'{request}'");
            }
        }
        catch (OperationCanceledException)
        {
            return hosts;
        }
    }

    private sealed class FunctionProject : IProjectMetadata
    {
        /// <summary>Aspire wants a file that exists.</summary>
        public string ProjectPath => typeof(FunctionProject).Assembly.Location;
    }

    /// <summary>The AWS package runs its checks in the background and reports their end only here.</summary>
    private sealed class CheckLog : ILoggerFactory, ILogger
    {
        private readonly Channel<string> _checks = Channel.CreateUnbounded<string>();

        internal async Task ExpectAsync(string result, int count)
        {
            using var hang = HangGuard.After(TimeSpan.FromSeconds(30));
            for (var check = 0; check < count; check++)
            {
                var message = await _checks.Reader.ReadAsync(hang.Token);

                if (!message.Contains(result, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException($"Expected '{result}', got '{message}'.");
                }
            }
        }

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var message = formatter(state, exception);

            if (message.Contains("AWS SDK config", StringComparison.Ordinal))
            {
                _checks.Writer.TryWrite(message);
            }
        }

        public bool IsEnabled(LogLevel logLevel) => true;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public ILogger CreateLogger(string categoryName) => this;

        public void AddProvider(ILoggerProvider provider) => throw new NotSupportedException();

        public void Dispose() => _checks.Writer.TryComplete();
    }
}
