using Microsoft.Extensions.Hosting;

namespace Aspire.Hosting.LocalStack.Unit.Tests.Aws;

public sealed class SequentialHostedStartupTests
{
    private const string EmulatorName = "localstack";
    private const string LateWorkloadName = "late-worker";

    public enum StartupMode
    {
        Default,
        SequentialInCode,
        ConcurrentInCode,
        ConcurrentInConfiguration,
    }

    [Test]
    [Arguments(StartupMode.ConcurrentInCode)]
    [Arguments(StartupMode.ConcurrentInConfiguration)]
    public async Task Concurrent_Startup_With_An_Enabled_Emulator_Stops_Before_Any_Hosted_Service(StartupMode mode)
    {
        var builder = CreateBuilder(mode, emulatorEnabled: true);
        var lateStarting = AddLateAwsMountWorkload(builder);
        var orchestrator = ReplaceOrchestrator(builder);
        await using var app = builder.Build();

        var error = await Assert.That(() => app.StartAsync()).Throws<Exception>();

        await Assert.That(orchestrator.Entered).IsFalse().Because("the rejection precedes Aspire's orchestrator");
        await Assert.That(lateStarting.Entered).IsFalse().Because("the rejection precedes every hosted StartingAsync");
        await Assert.That(error).IsTypeOf<DistributedApplicationException>();
        await Assert.That(error!.Message).IsEqualTo(
            "AWS cloud emulator 'localstack' (LocalStack) cannot run with concurrent hosted-service startup: " +
            "the AWS cloud emulator needs sequential hosted-service startup. " +
            "Set HostOptions.ServicesStartConcurrently to false, or disable 'localstack' (Aspire:Hosting:LocalStack:Enabled=false).");
    }

    [Test]
    public async Task Sequential_Startup_Rejects_A_Mount_Added_In_StartingAsync_Before_The_Orchestrator()
    {
        var builder = CreateBuilder(StartupMode.SequentialInCode, emulatorEnabled: true);
        var lateStarting = AddLateAwsMountWorkload(builder);
        var orchestrator = ReplaceOrchestrator(builder);
        await using var app = builder.Build();

        var error = await Assert.That(() => app.StartAsync()).Throws<Exception>();

        await Assert.That(lateStarting.Entered).IsTrue();
        await Assert.That(orchestrator.Entered).IsFalse().Because("the late mount must be rejected before Aspire starts");
        await Assert.That(error).IsTypeOf<DistributedApplicationException>();
        await Assert.That(error!.Message).IsEqualTo(
            "Container 'late-worker' mounts a '.aws' path without an AWS connection style. " +
            "Remove the mount and select an AWS connection style if the container needs the emulator.");
    }

    [Test]
    [Arguments(StartupMode.Default, true)]
    [Arguments(StartupMode.SequentialInCode, true)]
    [Arguments(StartupMode.ConcurrentInCode, false)]
    [Arguments(StartupMode.ConcurrentInConfiguration, false)]
    public async Task Startup_Reaches_The_Orchestrator_When_Sequential_Or_When_The_Emulator_Is_Disabled(StartupMode mode, bool emulatorEnabled)
    {
        var builder = CreateBuilder(mode, emulatorEnabled);
        var orchestrator = ReplaceOrchestrator(builder);
        await using var app = builder.Build();

        var error = await Assert.That(() => app.StartAsync()).ThrowsExactly<InvalidOperationException>();

        await Assert.That(error).IsSameReferenceAs(orchestrator.StopBeforeDcp);
        await Assert.That(orchestrator.Entered).IsTrue();
    }

    private static IDistributedApplicationBuilder CreateBuilder(StartupMode mode, bool emulatorEnabled)
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        switch (mode)
        {
            case StartupMode.SequentialInCode:
                builder.Services.Configure<HostOptions>(options => options.ServicesStartConcurrently = false);
                break;
            case StartupMode.ConcurrentInCode:
                builder.Services.Configure<HostOptions>(options => options.ServicesStartConcurrently = true);
                break;
            case StartupMode.ConcurrentInConfiguration:
                builder.Configuration["servicesStartConcurrently"] = "true";
                break;
        }

        builder.AddLocalStack(EmulatorName, options => options.WithEnabled(emulatorEnabled)).WithLegacyRuntime();
        return builder;
    }

    private static LateWorkloadProbe AddLateAwsMountWorkload(IDistributedApplicationBuilder builder)
    {
        var probe = new LateWorkloadProbe(() => builder.AddContainer(LateWorkloadName, "unused-test-image")
            .WithAnnotation(new ContainerMountAnnotation(null, "/root/.aws", ContainerMountType.Volume, isReadOnly: false)));
        builder.Services.AddHostedService(_ => probe);
        return probe;
    }

    /// <summary>Stands in for Aspire's orchestrator so no test can start DCP; call it after the package's registrations.</summary>
    private static OrchestratorRecorder ReplaceOrchestrator(IDistributedApplicationBuilder builder)
    {
        var descriptor = builder.Services.Single(service => service.ServiceType == typeof(IHostedService) &&
            service.ImplementationType?.FullName == PreOrchestratorHostedService.AspireOrchestratorHostService);
        var recorder = new OrchestratorRecorder();
        builder.Services[builder.Services.IndexOf(descriptor)] = ServiceDescriptor.Singleton<IHostedService>(recorder);
        return recorder;
    }

    private sealed class OrchestratorRecorder : IHostedService
    {
        internal InvalidOperationException StopBeforeDcp { get; } = new("The orchestrator recorder was entered.");
        internal bool Entered { get; private set; }

        public Task StartAsync(CancellationToken cancellationToken)
        {
            Entered = true;
            throw StopBeforeDcp;
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class LateWorkloadProbe(Action addWorkload) : IHostedLifecycleService
    {
        internal bool Entered { get; private set; }

        public Task StartingAsync(CancellationToken cancellationToken)
        {
            Entered = true;
            addWorkload();
            return Task.CompletedTask;
        }

        public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
