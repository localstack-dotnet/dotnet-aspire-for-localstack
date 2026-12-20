using Aspire.Hosting.Eventing;
using Aspire.Hosting.LocalStack.Unit.Tests.Aws;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using TUnit.Assertions.Enums;

namespace Aspire.Hosting.LocalStack.Unit.Tests.LocalStack;

public class LocalStackActivationTests
{
    private const string OrchestratorHostService = "Aspire.Hosting.Orchestrator.OrchestratorHostService";

    [Test]
    public async Task Capture_Is_Registered_Before_The_Aspire_Orchestrator_In_The_Built_Host()
    {
        var builder = CreateRunBuilder();
        builder.AddLocalStack();
        await using var app = builder.Build();

        var services = app.Services.GetServices<IHostedService>().ToArray();
        var capture = Array.FindIndex(services, service => service is LocalStackActivationImageCapture);
        var orchestrator = Array.FindIndex(services, service => service.GetType().FullName == OrchestratorHostService);

        await Assert.That(capture).IsGreaterThanOrEqualTo(0);
        await Assert.That(orchestrator).IsGreaterThan(capture);
    }

    [Test]
    public async Task Capture_Registration_Rejects_A_Missing_Aspire_Orchestrator()
    {
        var builder = CreateRunBuilder();
        var descriptor = builder.Services.Single(service => service.ServiceType == typeof(IHostedService)
            && service.ImplementationType?.FullName == OrchestratorHostService);
        builder.Services.Remove(descriptor);

        var error = await Assert.That(() => LocalStackActivationImageCapture.Register(builder.Services))
            .ThrowsExactly<InvalidOperationException>();

        await Assert.That(error!.Message).IsEqualTo("The Aspire orchestrator hosted service registration was not found.");
    }

    [Test]
    [Arguments("docker.io")]
    [Arguments("index.docker.io")]
    public async Task Current_Selected_In_A_Later_StartingAsync_Still_Requires_A_Token(string registry)
    {
        var builder = CreateRunBuilder();
        var localStack = builder.AddLocalStack("emulator").WithLegacyRuntime().WithExplicitStart();
        var selector = Substitute.For<IHostedLifecycleService>();
        selector.StartingAsync(Arg.Any<CancellationToken>()).Returns(async _ =>
        {
            await Task.Yield();
            localStack.WithImageRegistry(registry);
            localStack.WithImageTag(LocalStackContainerImageTags.Tag);
        });
        builder.Services.AddSingleton<IHostedService>(selector);

        // Let the Generic Host drive startup, but stop before Aspire can start DCP.
        var orchestrator = builder.Services.Single(descriptor => descriptor.ServiceType == typeof(IHostedService)
            && descriptor.ImplementationType?.FullName == OrchestratorHostService);
        var stop = new InvalidOperationException("Stop before DCP starts.");
        var fence = Substitute.For<IHostedService>();
        fence.StartAsync(Arg.Any<CancellationToken>()).Returns(Task.FromException(stop));
        builder.Services.Insert(builder.Services.IndexOf(orchestrator), ServiceDescriptor.Singleton(fence));
        await using var app = builder.Build();

        var startupError = await Assert.That(() => app.StartAsync()).ThrowsExactly<InvalidOperationException>();
        await Assert.That(startupError).IsSameReferenceAs(stop);
        await AllocateEndpoints(app, localStack.Resource);
        var error = await Assert.That(async () => { await DiscoverDependencies(builder, localStack.Resource); })
            .ThrowsExactly<DistributedApplicationException>();
        await Assert.That(error!.Message).Contains("needs an activation token for image").And.Contains("LOCALSTACK_AUTH_TOKEN");
    }

    [Test]
    [Arguments(null)]
    [Arguments("")]
    [Arguments(" \t")]
    public async Task Missing_Token_On_The_Current_Image_Fails_Environment_Evaluation_With_The_Ways_Out(string? token)
    {
        var builder = CreateRunBuilder(token);
        var localStack = builder.AddLocalStack("enabled");
        await using var app = builder.Build();

        // The decision waits for the environment, where a raw WithEnvironment value would be visible.
        await PublishBeforeStart(app);
        await AllocateEndpoints(app, localStack.Resource);
        await StartResource(app, localStack.Resource);
        var error = await Assert.That(async () => { await EvaluateEnvironment(builder, localStack.Resource); }).ThrowsExactly<DistributedApplicationException>();

        await Assert.That(error!.Message).Contains("LocalStack resource 'enabled' needs an activation token for image")
            .And.Contains("LOCALSTACK_AUTH_TOKEN").And.Contains("WithAuthToken(").And.Contains("WithLegacyRuntime()")
            .And.Contains(TooLateGuidance);
        await Assert.That(builder.Resources.OfType<ParameterResource>()).IsEmpty();
    }

    [Test]
    [Arguments(null)]
    [Arguments("")]
    public async Task Unqualified_Current_Image_Requires_A_Token_At_Explicit_Start_Creation(string? registry)
    {
        var builder = CreateRunBuilder();
        var localStack = builder.AddLocalStack().WithImageRegistry(registry).WithExplicitStart();
        await using var app = builder.Build();

        await PublishBeforeStart(app);
        await AllocateEndpoints(app, localStack.Resource);

        var error = await Assert.That(async () => { await DiscoverDependencies(builder, localStack.Resource); })
            .ThrowsExactly<DistributedApplicationException>();
        await Assert.That(error!.Message).Contains("needs an activation token for image").And.Contains("LOCALSTACK_AUTH_TOKEN");
    }

    [Test]
    [Arguments("")]
    [Arguments(" \t")]
    public async Task Blank_Raw_Token_On_The_Current_Image_Fails_With_The_Guidance(string raw)
    {
        var builder = CreateRunBuilder();
        var localStack = builder.AddLocalStack("enabled").WithEnvironment("LOCALSTACK_AUTH_TOKEN", raw);
        await using var app = builder.Build();

        await PublishBeforeStart(app);
        await AllocateEndpoints(app, localStack.Resource);
        await StartResource(app, localStack.Resource);
        var error = await Assert.That(async () => { await EvaluateEnvironment(builder, localStack.Resource); }).ThrowsExactly<DistributedApplicationException>();

        await Assert.That(error!.Message).Contains("LocalStack resource 'enabled' needs an activation token")
            .And.Contains("WithAuthToken(").And.Contains("A blank LOCALSTACK_AUTH_TOKEN set with WithEnvironment does not count")
            .And.Contains(TooLateGuidance);
    }

    [Test]
    [Arguments(RawTokenForm.Literal)]
    [Arguments(RawTokenForm.Parameter)]
    [Arguments(RawTokenForm.Expression)]
    public async Task Non_Blank_Raw_Token_Activates_The_Current_Image_Without_A_Warning(RawTokenForm form)
    {
        var builder = CreateRunBuilder();
        // Resolving the raw parameter would throw; a parameter or expression counts as present without resolution.
        var rawParameter = builder.AddParameter("raw-token", () => throw new InvalidOperationException("The raw parameter was resolved."));
        var expression = ReferenceExpression.Create($"{rawParameter.Resource}");
        object expected = form switch
        {
            RawTokenForm.Literal => "synthetic-raw-token",
            RawTokenForm.Parameter => rawParameter.Resource,
            RawTokenForm.Expression => expression,
            _ => throw new ArgumentOutOfRangeException(nameof(form)),
        };
        var localStack = builder.AddLocalStack("enabled");
        _ = form switch
        {
            RawTokenForm.Literal => localStack.WithEnvironment("LOCALSTACK_AUTH_TOKEN", "synthetic-raw-token"),
            RawTokenForm.Parameter => localStack.WithEnvironment("LOCALSTACK_AUTH_TOKEN", rawParameter),
            RawTokenForm.Expression => localStack.WithEnvironment("LOCALSTACK_AUTH_TOKEN", expression),
            _ => throw new ArgumentOutOfRangeException(nameof(form)),
        };
        await using var app = builder.Build();

        await PublishBeforeStart(app);
        await AllocateEndpoints(app, localStack.Resource);
        await StartResource(app, localStack.Resource);
        await DiscoverDependencies(builder, localStack.Resource);
        var environment = await EvaluateEnvironment(builder, localStack.Resource);

        await Assert.That(Equals(environment["LOCALSTACK_AUTH_TOKEN"], expected)).IsTrue();
        await Assert.That(builder.Resources.OfType<ParameterResource>().Single()).IsSameReferenceAs(rawParameter.Resource);
        await Assert.That(await ResourceLog(app, localStack.Resource)).IsEmpty();
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task Raw_Token_Passes_Through_Unchanged_Without_A_Package_Source(bool legacy)
    {
        var builder = CreateRunBuilder();
        var localStack = builder.AddLocalStack().WithEnvironment("LOCALSTACK_AUTH_TOKEN", "synthetic-raw-token");
        if (legacy)
        {
            localStack.WithLegacyRuntime();
        }

        await using var app = builder.Build();

        await PublishBeforeStart(app);
        await AllocateEndpoints(app, localStack.Resource);
        await StartResource(app, localStack.Resource);
        await DiscoverDependencies(builder, localStack.Resource);
        var environment = await EvaluateEnvironment(builder, localStack.Resource);

        await Assert.That(environment["LOCALSTACK_AUTH_TOKEN"]).IsEqualTo("synthetic-raw-token");
        await Assert.That(builder.Resources.OfType<ParameterResource>()).IsEmpty();
        await Assert.That(await ResourceLog(app, localStack.Resource)).IsEmpty();
    }

    [Test]
    [Arguments(null)]
    [Arguments("synthetic-mixed-token")]
    public async Task Mixed_Composition_Cleans_Disabled_Waits_Before_Enabled_Activation_Validation(string? token)
    {
        var builder = CreateRunBuilder(token);
        var disabled = builder.AddLocalStack("disabled", options => options.WithEnabled(false));
        var enabled = builder.AddLocalStack("enabled");
        var worker = builder.AddContainer("worker", "unused-test-image").WaitFor(disabled).WaitFor(enabled);
        await using var app = builder.Build();

        await PublishBeforeStart(app);
        await AllocateEndpoints(app, enabled.Resource);
        await StartResource(app, enabled.Resource);
        if (token is null)
        {
            var error = await Assert.That(async () => { await EvaluateEnvironment(builder, enabled.Resource); }).ThrowsExactly<DistributedApplicationException>();
            await Assert.That(error!.Message).Contains("'enabled'").And.Contains("LOCALSTACK_AUTH_TOKEN")
                .And.DoesNotContain("'disabled'");
            await Assert.That(builder.Resources.OfType<ParameterResource>()).IsEmpty();
        }
        else
        {
            var parameter = builder.Resources.OfType<ParameterResource>().Single();
            await Assert.That(parameter.Name).IsEqualTo("enabled-auth-token");
            var environment = await EvaluateEnvironment(builder, enabled.Resource);
            await Assert.That(ReferenceEquals(environment["LOCALSTACK_AUTH_TOKEN"], parameter)).IsTrue();
            await Assert.That(disabled.Resource.Annotations).IsEmpty();
        }

        await Assert.That(worker.Resource.Annotations.OfType<WaitAnnotation>().Select(wait => wait.Resource.Name))
            .IsEquivalentTo(["enabled"], CollectionOrdering.Matching);
        await Assert.That(worker.Resource.Annotations.OfType<ResourceRelationshipAnnotation>()
            .Select(relationship => relationship.Resource.Name)).Contains("disabled");
    }

    [Test]
    public async Task Configured_Token_Becomes_A_Secret_Config_Parameter_At_BeforeStart()
    {
        var builder = CreateRunBuilder();
        var trap = new TokenReadTrapProvider();
        builder.Configuration.Sources.Add(new TokenReadTrapSource(trap));
        var localStack = builder.AddLocalStack().WithLegacyRuntime();
        await Assert.That(builder.Resources.OfType<ParameterResource>()).IsEmpty();
        await using var app = builder.Build();
        await Assert.That(trap.Reads).IsEqualTo(0);

        await PublishBeforeStart(app);
        await AllocateEndpoints(app, localStack.Resource);
        await StartResource(app, localStack.Resource);
        var environment = await EvaluateEnvironment(builder, localStack.Resource);

        var parameter = builder.Resources.OfType<ParameterResource>().Single();
        await Assert.That(parameter.Name).IsEqualTo("localstack-auth-token");
        await Assert.That(parameter.Secret).IsTrue();
        await Assert.That(parameter.Default is null).IsTrue();
        var isBoundToExpectedParameter = environment.TryGetValue("LOCALSTACK_AUTH_TOKEN", out var binding)
            && ReferenceEquals(binding, parameter);
        await Assert.That(isBoundToExpectedParameter).IsTrue();
        // Selecting the source checks presence once; binding and environment evaluation do not resolve the value.
        await Assert.That(trap.Reads).IsEqualTo(1);
        // Core's initial snapshot records the configuration key, not the value or a published default.
        var initial = parameter.Annotations.OfType<ResourceSnapshotAnnotation>().Single().InitialSnapshot;
        await Assert.That(initial.Properties.Single(property => property.Name == "resource.source").Value as string)
            .IsEqualTo("LOCALSTACK_AUTH_TOKEN");
        await Assert.That(await parameter.GetValueAsync(CancellationToken.None)).IsEqualTo(TokenReadTrapProvider.Value);
        await Assert.That(trap.Reads).IsEqualTo(2);
    }

    [Test]
    public async Task Activation_Parameter_Name_Is_Bounded_For_A_64_Character_Emulator_Name()
    {
        var builder = CreateRunBuilder("synthetic-name-probe");
        var prefix = "a" + new string('b', 51);
        builder.AddLocalStack(prefix + "-abcdefghijk");
        await using var app = builder.Build();

        await PublishBeforeStart(app);

        var parameter = builder.Resources.OfType<ParameterResource>().Single();
        await Assert.That(parameter.Name).IsEqualTo(prefix + "-auth-token");
        await Assert.That(parameter.Name.Length).IsLessThanOrEqualTo(64);
        await Assert.That(parameter.Secret).IsTrue();
    }

    [Test]
    [Arguments(64, "-auth-token")]
    [Arguments(63, "-auth-token")]
    [Arguments(64, "-AUTH-TOKEN")]
    public async Task Activation_Parameter_Name_Differs_From_An_Emulator_Name_That_Already_Ends_With_The_Suffix(
        int emulatorNameLength, string ending)
    {
        var builder = CreateRunBuilder("synthetic-name-probe");
        var prefix = "a" + new string('b', emulatorNameLength - ending.Length - 1);
        builder.AddLocalStack(prefix + ending);
        await using var app = builder.Build();

        await PublishBeforeStart(app);

        // The bounded name would equal the emulator's own name, so the prefix gives up one more character.
        var parameter = builder.Resources.OfType<ParameterResource>().Single();
        await Assert.That(parameter.Name).IsEqualTo(prefix[..^1] + "-auth-token");
    }

    [Test]
    public async Task Activation_Parameter_Name_Drops_A_Hyphen_That_Shortening_The_Prefix_Exposes()
    {
        var builder = CreateRunBuilder("synthetic-name-probe");
        var prefix = "a" + new string('b', 50);
        builder.AddLocalStack(prefix + "-c-auth-token");
        await using var app = builder.Build();

        await PublishBeforeStart(app);

        // Giving up the "c" leaves a hyphen before the suffix, and Aspire rejects consecutive hyphens.
        var parameter = builder.Resources.OfType<ParameterResource>().Single();
        await Assert.That(parameter.Name).IsEqualTo(prefix + "-auth-token");
    }

    [Test]
    public async Task Configured_Activation_Rejects_The_Parameter_Name_Collision()
    {
        var builder = CreateRunBuilder("synthetic-collision-probe");
        builder.AddParameter("LOCALSTACK-AUTH-TOKEN", () => "synthetic-control", secret: true);
        builder.AddLocalStack();
        await using var app = builder.Build();

        var error = await Assert.That(() => PublishBeforeStart(app)).ThrowsExactly<DistributedApplicationException>();

        await Assert.That(error!.Message).Contains("'localstack-auth-token'").And.Contains("WithAuthToken(parameter)");
        await Assert.That(builder.Resources.OfType<ParameterResource>().Single().Name).IsEqualTo("LOCALSTACK-AUTH-TOKEN");
    }

    [Test]
    [Arguments(" ")]
    [Arguments("synthetic-raw-token")]
    public async Task Configured_Token_Wins_Over_A_Raw_Environment_Value(string raw)
    {
        var builder = CreateRunBuilder("synthetic-configured");
        var localStack = builder.AddLocalStack().WithEnvironment("LOCALSTACK_AUTH_TOKEN", raw);
        await using var app = builder.Build();

        await PublishBeforeStart(app);
        await AllocateEndpoints(app, localStack.Resource);
        await StartResource(app, localStack.Resource);
        var environment = await EvaluateEnvironment(builder, localStack.Resource);

        var parameter = builder.Resources.OfType<ParameterResource>().Single();
        await Assert.That(parameter.Name).IsEqualTo("localstack-auth-token");
        await Assert.That(ReferenceEquals(environment["LOCALSTACK_AUTH_TOKEN"], parameter)).IsTrue();
    }

    [Test]
    public async Task Caller_Token_Wins_Over_Configuration_And_A_Raw_Environment_Value()
    {
        var builder = CreateRunBuilder("synthetic-configured");
        var caller = builder.AddParameter("caller-token", () => "synthetic-caller", secret: true);
        var localStack = builder.AddLocalStack().WithEnvironment("LOCALSTACK_AUTH_TOKEN", "synthetic-raw-token").WithAuthToken(caller);
        await using var app = builder.Build();

        await PublishBeforeStart(app);
        await AllocateEndpoints(app, localStack.Resource);
        await StartResource(app, localStack.Resource);
        var environment = await EvaluateEnvironment(builder, localStack.Resource);

        await Assert.That(builder.Resources.OfType<ParameterResource>().Single()).IsSameReferenceAs(caller.Resource);
        await Assert.That(ReferenceEquals(environment["LOCALSTACK_AUTH_TOKEN"], caller.Resource)).IsTrue();
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task Replacing_A_Raw_Token_Writes_One_Warning_Without_The_Value(bool callerOwned)
    {
        var builder = CreateRunBuilder("synthetic-configured-value");
        var localStack = builder.AddLocalStack("emulator").WithEnvironment("LOCALSTACK_AUTH_TOKEN", "synthetic-raw-value");
        if (callerOwned)
        {
            localStack.WithAuthToken(builder.AddParameter("caller-token", () => "synthetic-caller-value", secret: true));
        }

        await using var app = builder.Build();

        await PublishBeforeStart(app);
        await AllocateEndpoints(app, localStack.Resource);
        await StartResource(app, localStack.Resource);
        // Aspire's first evaluation on a start is cached dependency discovery, whose context has no logger.
        await DiscoverDependencies(builder, localStack.Resource);

        var warning = await Assert.That(await ResourceLog(app, localStack.Resource)).HasSingleItem();
        await Assert.That(warning).Contains("'emulator'").And.Contains("LOCALSTACK_AUTH_TOKEN")
            .And.Contains("WithEnvironment").And.Contains("WithAuthToken");
        foreach (var value in new[] { "synthetic-raw-value", "synthetic-configured-value", "synthetic-caller-value" })
        {
            await Assert.That(warning).DoesNotContain(value);
        }
    }

    [Test]
    public async Task Override_Warning_Is_Written_Once_Per_Start_And_Again_After_A_Restart()
    {
        var builder = CreateRunBuilder("synthetic-configured");
        var localStack = builder.AddLocalStack().WithEnvironment("LOCALSTACK_AUTH_TOKEN", "synthetic-raw-token");
        await using var app = builder.Build();

        // Within one start: cached discovery first, then the cached result again and an uncached evaluation.
        await PublishBeforeStart(app);
        await AllocateEndpoints(app, localStack.Resource);
        await StartResource(app, localStack.Resource);
        await DiscoverDependencies(builder, localStack.Resource);
        await DiscoverDependencies(builder, localStack.Resource);
        await DiscoverDependencies(builder, localStack.Resource, cacheResults: false);
        await Assert.That(await ResourceLog(app, localStack.Resource)).HasSingleItem();

        // A restart publishes the start event again and evaluates the environment again. Aspire clears its callback
        // cache internally first; an uncached discovery is the closest public evaluation.
        await StartResource(app, localStack.Resource);
        await DiscoverDependencies(builder, localStack.Resource, cacheResults: false);
        var environment = await EvaluateEnvironment(builder, localStack.Resource);

        await Assert.That((await ResourceLog(app, localStack.Resource)).Length).IsEqualTo(2);
        await Assert.That(ReferenceEquals(environment["LOCALSTACK_AUTH_TOKEN"],
            builder.Resources.OfType<ParameterResource>().Single())).IsTrue();
    }

    [Test]
    public async Task Caller_Token_Wins_Over_A_Raw_Value_From_A_Later_BeforeStart_Subscriber()
    {
        var builder = CreateRunBuilder();
        var caller = builder.AddParameter("caller-token", () => "synthetic-caller", secret: true);
        var localStack = builder.AddLocalStack().WithAuthToken(caller);
        builder.Eventing.Subscribe<BeforeStartEvent>((_, _) =>
        {
            localStack.WithEnvironment("LOCALSTACK_AUTH_TOKEN", "synthetic-raw-token");
            return Task.CompletedTask;
        });
        await using var app = builder.Build();

        await PublishBeforeStart(app);
        await AllocateEndpoints(app, localStack.Resource);
        await StartResource(app, localStack.Resource);
        await DiscoverDependencies(builder, localStack.Resource);
        var environment = await EvaluateEnvironment(builder, localStack.Resource);

        await Assert.That(ReferenceEquals(environment["LOCALSTACK_AUTH_TOKEN"], caller.Resource)).IsTrue();
        await Assert.That(await ResourceLog(app, localStack.Resource)).HasSingleItem();
    }

    [Test]
    public async Task Raw_Token_From_A_Later_BeforeStart_Subscriber_Activates_The_Current_Image()
    {
        var builder = CreateRunBuilder();
        var localStack = builder.AddLocalStack();
        builder.Eventing.Subscribe<BeforeStartEvent>((_, _) =>
        {
            localStack.WithEnvironment("LOCALSTACK_AUTH_TOKEN", "synthetic-raw-token");
            return Task.CompletedTask;
        });
        await using var app = builder.Build();

        await PublishBeforeStart(app);
        await AllocateEndpoints(app, localStack.Resource);
        await StartResource(app, localStack.Resource);
        var environment = await EvaluateEnvironment(builder, localStack.Resource);

        await Assert.That(environment["LOCALSTACK_AUTH_TOKEN"]).IsEqualTo("synthetic-raw-token");
    }

    [Test]
    public async Task Raw_Token_From_ConnectionStringAvailable_Activates_The_Current_Image_On_A_Normal_Start()
    {
        var builder = CreateRunBuilder();
        var localStack = builder.AddLocalStack("emulator");
        builder.Eventing.Subscribe<ConnectionStringAvailableEvent>(localStack.Resource, (_, _) =>
        {
            localStack.WithEnvironment("LOCALSTACK_AUTH_TOKEN", "synthetic-raw-token");
            return Task.CompletedTask;
        });
        await using var app = builder.Build();

        await StartNormally(app, localStack.Resource);
        await DiscoverDependencies(builder, localStack.Resource);
        var environment = await EvaluateEnvironment(builder, localStack.Resource);

        await Assert.That(environment["LOCALSTACK_AUTH_TOKEN"]).IsEqualTo("synthetic-raw-token");
        await Assert.That(await ResourceLog(app, localStack.Resource)).IsEmpty();
    }

    [Test]
    public async Task Caller_Token_Wins_Over_A_Raw_Value_From_ConnectionStringAvailable_On_A_Normal_Start()
    {
        var builder = CreateRunBuilder();
        var caller = builder.AddParameter("caller-token", () => "synthetic-caller", secret: true);
        var localStack = builder.AddLocalStack("emulator").WithAuthToken(caller);
        builder.Eventing.Subscribe<ConnectionStringAvailableEvent>(localStack.Resource, (_, _) =>
        {
            localStack.WithEnvironment("LOCALSTACK_AUTH_TOKEN", "synthetic-raw-token");
            return Task.CompletedTask;
        });
        await using var app = builder.Build();

        await StartNormally(app, localStack.Resource);
        await DiscoverDependencies(builder, localStack.Resource);
        var environment = await EvaluateEnvironment(builder, localStack.Resource);

        await Assert.That(ReferenceEquals(environment["LOCALSTACK_AUTH_TOKEN"], caller.Resource)).IsTrue();
        await Assert.That(await ResourceLog(app, localStack.Resource)).HasSingleItem();
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task Limit_A_Raw_Value_From_A_Later_Start_Handler_Wins_Or_Fails_On_A_Normal_Start(bool callerOwned)
    {
        // Limit pin, deliberately the opposite of the precedence rule: a raw value written after the package's callback
        // was added is not seen in time, so it overrides the package's token or fails the current image.
        var builder = CreateRunBuilder();
        var caller = builder.AddParameter("caller-token", () => "synthetic-caller", secret: true);
        var localStack = builder.AddLocalStack("emulator");
        if (callerOwned)
        {
            localStack.WithAuthToken(caller);
        }

        // Runs after the package's BeforeStart work, so this start handler is registered after the package's.
        builder.Eventing.Subscribe<BeforeStartEvent>((_, _) =>
        {
            builder.Eventing.Subscribe<BeforeResourceStartedEvent>(localStack.Resource, (_, _) =>
            {
                localStack.WithEnvironment("LOCALSTACK_AUTH_TOKEN", "synthetic-raw-token");
                return Task.CompletedTask;
            });
            return Task.CompletedTask;
        });
        await using var app = builder.Build();

        await StartNormally(app, localStack.Resource);

        await AssertTooLateRawValue(builder, app, localStack.Resource, callerOwned);
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task Limit_A_Raw_Value_From_A_Later_Allocation_Handler_Wins_Or_Fails_On_A_Persistent_Explicit_Start(bool callerOwned)
    {
        // Limit pin, deliberately the opposite of the precedence rule: a raw value written after the package's callback
        // was added is not seen in time, so it overrides the package's token or fails the current image.
        var builder = CreateRunBuilder();
        var caller = builder.AddParameter("caller-token", () => "synthetic-caller", secret: true);
        var localStack = builder.AddLocalStack("emulator").WithLifetime(ContainerLifetime.Persistent).WithExplicitStart();
        if (callerOwned)
        {
            localStack.WithAuthToken(caller);
        }

        // Runs after the package's BeforeStart work, so this allocation handler is registered after the package's.
        builder.Eventing.Subscribe<BeforeStartEvent>((_, _) =>
        {
            builder.Eventing.Subscribe<ResourceEndpointsAllocatedEvent>(localStack.Resource, (_, _) =>
            {
                localStack.WithEnvironment("LOCALSTACK_AUTH_TOKEN", "synthetic-raw-token");
                return Task.CompletedTask;
            });
            return Task.CompletedTask;
        });
        await using var app = builder.Build();

        // Aspire creates this container, and evaluates its environment, before any start event.
        await PublishBeforeStart(app);
        await AllocateEndpoints(app, localStack.Resource);

        await AssertTooLateRawValue(builder, app, localStack.Resource, callerOwned);
    }

    [Test]
    public async Task Limit_A_Raw_Value_From_ConnectionStringAvailable_Misses_A_Persistent_Explicit_Start_Creation_And_Wins_On_Restart()
    {
        // Limit pin: on the first creation the caller's token sticks, because Aspire evaluates this container before
        // ConnectionStringAvailable. On a restart the late raw value is evaluated after the package's callback and wins,
        // deliberately the opposite of the precedence rule.
        var builder = CreateRunBuilder();
        var caller = builder.AddParameter("caller-token", () => "synthetic-caller", secret: true);
        var localStack = builder.AddLocalStack("emulator").WithLifetime(ContainerLifetime.Persistent).WithExplicitStart()
            .WithAuthToken(caller);
        builder.Eventing.Subscribe<ConnectionStringAvailableEvent>(localStack.Resource, (_, _) =>
        {
            localStack.WithEnvironment("LOCALSTACK_AUTH_TOKEN", "synthetic-raw-token");
            return Task.CompletedTask;
        });
        await using var app = builder.Build();

        await PublishBeforeStart(app);
        await AllocateEndpoints(app, localStack.Resource);
        var created = await EvaluateEnvironment(builder, localStack.Resource);
        await PublishConnectionStringAvailable(app, localStack.Resource);
        await StartResource(app, localStack.Resource);
        await StartResource(app, localStack.Resource);
        var restarted = await EvaluateEnvironment(builder, localStack.Resource);

        await Assert.That(ReferenceEquals(created["LOCALSTACK_AUTH_TOKEN"], caller.Resource)).IsTrue();
        await Assert.That(restarted["LOCALSTACK_AUTH_TOKEN"]).IsEqualTo("synthetic-raw-token");
    }

    [Test]
    public async Task Caller_Token_Reaches_A_Persistent_Explicit_Start_Container_Created_Before_Its_Start_Event()
    {
        var builder = CreateRunBuilder();
        var caller = builder.AddParameter("caller-token", () => "synthetic-caller", secret: true);
        var localStack = builder.AddLocalStack("emulator").WithLifetime(ContainerLifetime.Persistent).WithExplicitStart()
            .WithEnvironment("LOCALSTACK_AUTH_TOKEN", "synthetic-raw-token").WithAuthToken(caller);
        await using var app = builder.Build();

        // Aspire creates a persistent explicit-start container, evaluating its environment, before any start event.
        await PublishBeforeStart(app);
        await AllocateEndpoints(app, localStack.Resource);
        await DiscoverDependencies(builder, localStack.Resource);
        var environment = await EvaluateEnvironment(builder, localStack.Resource);

        await Assert.That(ReferenceEquals(environment["LOCALSTACK_AUTH_TOKEN"], caller.Resource)).IsTrue();
        var warning = await Assert.That(await ResourceLog(app, localStack.Resource)).HasSingleItem();
        await Assert.That(warning).Contains("'emulator'").And.DoesNotContain("synthetic-");
    }

    [Test]
    public async Task Missing_Token_Fails_A_Persistent_Explicit_Start_Container_At_Creation()
    {
        var builder = CreateRunBuilder();
        var localStack = builder.AddLocalStack("emulator").WithLifetime(ContainerLifetime.Persistent).WithExplicitStart();
        await using var app = builder.Build();

        await PublishBeforeStart(app);
        await AllocateEndpoints(app, localStack.Resource);
        var error = await Assert.That(async () => { await EvaluateEnvironment(builder, localStack.Resource); }).ThrowsExactly<DistributedApplicationException>();

        await Assert.That(error!.Message).Contains("LocalStack resource 'emulator' needs an activation token");
    }

    [Test]
    public async Task Cached_Discovery_Finds_The_Caller_Parameter_After_Explicit_Start_Binding()
    {
        var builder = CreateRunBuilder();
        var reads = 0;
        var parameter = builder.AddParameter("caller-activation", () =>
        {
            reads++;
            return "synthetic-activation";
        }, secret: true);
        var localStack = builder.AddLocalStack("emulator").WithLifetime(ContainerLifetime.Persistent).WithExplicitStart()
            .WithEnvironment("KEEP", "synthetic-control").WithAuthToken(parameter);
        await using var app = builder.Build();
        await PublishBeforeStart(app);

        var before = await DiscoverDependencies(builder, localStack.Resource);
        await AllocateEndpoints(app, localStack.Resource);
        var cached = await DiscoverDependencies(builder, localStack.Resource);
        var uncached = await DiscoverDependencies(builder, localStack.Resource, cacheResults: false);

        await Assert.That(before).DoesNotContain(parameter.Resource);
        await Assert.That(cached).Contains(parameter.Resource);
        await Assert.That(uncached).Contains(parameter.Resource);
        await Assert.That(reads).IsEqualTo(0);
    }

    [Test]
    [Arguments(false, null)]
    [Arguments(true, null)]
    [Arguments(true, "")]
    [Arguments(true, " \t")]
    public async Task Cached_Discovery_Rejects_A_Null_Or_Blank_Raw_Token_At_Explicit_Start_Creation(bool addRawToken, string? token)
    {
        var builder = CreateRunBuilder();
        var localStack = builder.AddLocalStack("emulator").WithLifetime(ContainerLifetime.Persistent).WithExplicitStart()
            .WithEnvironment("KEEP", "synthetic-control");
        if (addRawToken)
        {
            // The string overload converts null to an empty string. Preserve the raw callback value.
            localStack.WithEnvironment(context => context.EnvironmentVariables["LOCALSTACK_AUTH_TOKEN"] = token!);
        }

        await using var app = builder.Build();
        await PublishBeforeStart(app);
        await DiscoverDependencies(builder, localStack.Resource);
        await AllocateEndpoints(app, localStack.Resource);

        var error = await Assert.That(async () => { await DiscoverDependencies(builder, localStack.Resource); })
            .ThrowsExactly<DistributedApplicationException>();
        await Assert.That(error!.Message).Contains("LocalStack resource 'emulator' needs an activation token")
            .And.Contains("LOCALSTACK_AUTH_TOKEN");
        await Assert.That(builder.Resources.OfType<ParameterResource>()).IsEmpty();
    }

    [Test]
    public async Task Late_Legacy_Selection_Does_Not_Require_A_Token_At_Explicit_Start_Creation()
    {
        var builder = CreateRunBuilder();
        var localStack = builder.AddLocalStack("emulator").WithLifetime(ContainerLifetime.Persistent).WithExplicitStart();
        builder.Eventing.Subscribe<BeforeStartEvent>((_, _) =>
        {
            localStack.WithLegacyRuntime();
            return Task.CompletedTask;
        });
        await using var app = builder.Build();

        await PublishBeforeStart(app);
        await AllocateEndpoints(app, localStack.Resource);
        await DiscoverDependencies(builder, localStack.Resource);
        var environment = await EvaluateEnvironment(builder, localStack.Resource);

        await Assert.That(environment).DoesNotContainKey("LOCALSTACK_AUTH_TOKEN");
        await Assert.That(builder.Resources.OfType<ParameterResource>()).IsEmpty();
    }

    [Test]
    public async Task Late_Current_Selection_Requires_A_Token_At_Explicit_Start_Creation()
    {
        var builder = CreateRunBuilder();
        var localStack = builder.AddLocalStack("emulator").WithLegacyRuntime()
            .WithLifetime(ContainerLifetime.Persistent).WithExplicitStart();
        builder.Eventing.Subscribe<BeforeStartEvent>((_, _) =>
        {
            localStack.WithImageTag(LocalStackContainerImageTags.Tag);
            return Task.CompletedTask;
        });
        await using var app = builder.Build();

        await PublishBeforeStart(app);
        await AllocateEndpoints(app, localStack.Resource);
        var error = await Assert.That(async () => { await DiscoverDependencies(builder, localStack.Resource); })
            .ThrowsExactly<DistributedApplicationException>();

        await Assert.That(error!.Message).Contains("'emulator' needs an activation token")
            .And.Contains("LOCALSTACK_AUTH_TOKEN");
    }

    [Test]
    public async Task Explicit_Start_Custom_Image_Does_Not_Append_An_Activation_Callback()
    {
        var builder = CreateRunBuilder();
        var localStack = builder.AddLocalStack().WithImageRegistry("mirror.example").WithExplicitStart();
        await using var app = builder.Build();
        await PublishBeforeStart(app);
        var originalCount = localStack.Resource.Annotations.OfType<EnvironmentCallbackAnnotation>().Count();

        await AllocateEndpoints(app, localStack.Resource);
        await Assert.That(localStack.Resource.Annotations.OfType<EnvironmentCallbackAnnotation>().Count()).IsEqualTo(originalCount);

        await StartResource(app, localStack.Resource);
        await Assert.That(localStack.Resource.Annotations.OfType<EnvironmentCallbackAnnotation>().Count()).IsEqualTo(originalCount);
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task Allocation_Cannot_Change_The_Prepared_Images_Token_Requirement(bool preparedCurrent)
    {
        var builder = CreateRunBuilder();
        var localStack = builder.AddLocalStack("emulator").WithExplicitStart();
        var preparedTag = preparedCurrent ? LocalStackContainerImageTags.Tag : LocalStackContainerImageTags.LegacyTag;
        localStack.WithImageTag(preparedTag);
        builder.Eventing.Subscribe<ResourceEndpointsAllocatedEvent>(localStack.Resource, (_, _) =>
        {
            localStack.WithImageTag(preparedCurrent ? LocalStackContainerImageTags.LegacyTag : LocalStackContainerImageTags.Tag);
            return Task.CompletedTask;
        });
        await using var app = builder.Build();

        await PublishBeforeStart(app);
        await AllocateEndpoints(app, localStack.Resource);

        if (preparedCurrent)
        {
            var error = await Assert.That(async () => { await DiscoverDependencies(builder, localStack.Resource); })
                .ThrowsExactly<DistributedApplicationException>();
            await Assert.That(error!.Message).Contains($"needs an activation token for image {LocalStackContainerImageTags.Image}:{preparedTag}");
        }
        else
        {
            var environment = await EvaluateEnvironment(builder, localStack.Resource);
            await Assert.That(environment).DoesNotContainKey("LOCALSTACK_AUTH_TOKEN");
        }
    }

    [Test]
    public async Task Restart_Keeps_The_Prepared_Legacy_Decision_After_A_Model_Edit()
    {
        var builder = CreateRunBuilder();
        var localStack = builder.AddLocalStack("emulator").WithLegacyRuntime();
        await using var app = builder.Build();

        await StartNormally(app, localStack.Resource);
        await Assert.That(await EvaluateEnvironment(builder, localStack.Resource)).DoesNotContainKey("LOCALSTACK_AUTH_TOKEN");

        localStack.WithImageTag(LocalStackContainerImageTags.Tag);
        await StartResource(app, localStack.Resource);

        await Assert.That(await EvaluateEnvironment(builder, localStack.Resource)).DoesNotContainKey("LOCALSTACK_AUTH_TOKEN");
    }

    [Test]
    public async Task Deferred_Caller_Token_Is_Discovered_Without_Read_And_Its_Wait_Can_Be_Cancelled()
    {
        var builder = CreateRunBuilder();
        var reads = 0;
        var parameter = builder.AddParameter("pending-activation", () =>
        {
            reads++;
            return "synthetic-activation";
        }, secret: true);
        // Model Aspire's pending parameter before the host's parameter processor resolves its initial value.
        var waitProperty = typeof(ParameterResource).GetProperty("WaitForValueTcs", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Aspire's pending parameter storage was not found.");
        var pending = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        waitProperty.SetValue(parameter.Resource, pending);
        var localStack = builder.AddLocalStack().WithAuthToken(parameter);
        await using var app = builder.Build();

        await StartNormally(app, localStack.Resource);
        var dependencies = await DiscoverDependencies(builder, localStack.Resource);
        await Assert.That(dependencies).Contains(parameter.Resource);
        await Assert.That(reads).IsEqualTo(0);

        using var cancellation = new CancellationTokenSource();
        await Assert.That(async () =>
        {
            var value = parameter.Resource.GetValueAsync(cancellation.Token);
            await Assert.That(value.IsCompleted).IsFalse();
            await cancellation.CancelAsync();
            await value;
        }).Throws<OperationCanceledException>();
        await Assert.That(pending.Task.IsCompleted).IsFalse();
        await Assert.That(reads).IsEqualTo(0);
    }

    [Test]
    public async Task Rejecting_A_NonSecret_Parameter_Does_Not_Read_Or_Log_Its_Value()
    {
        const string marker = "synthetic-public-activation";
        var builder = CreateRunBuilder();
        var localStack = builder.AddLocalStack().WithLegacyRuntime();
        var reads = 0;
        var parameter = builder.AddParameter("public-activation", () =>
        {
            reads++;
            return marker;
        });

        var error = await Assert.That(() => localStack.WithAuthToken(parameter)).ThrowsExactly<ArgumentException>();

        await Assert.That(error!.ParamName).IsEqualTo("authToken");
        await Assert.That(error.Message).DoesNotContain(marker);
        await Assert.That(reads).IsEqualTo(0);
        await using var app = builder.Build();
        await StartNormally(app, localStack.Resource);
        await Assert.That(await EvaluateEnvironment(builder, localStack.Resource)).DoesNotContainKey("LOCALSTACK_AUTH_TOKEN");
    }

    [Test]
    public async Task Last_Explicit_Activation_Parameter_Wins()
    {
        var builder = CreateRunBuilder();
        var trap = new TokenReadTrapProvider();
        builder.Configuration.Sources.Add(new TokenReadTrapSource(trap));
        var firstReads = 0;
        var lastReads = 0;
        var first = builder.AddParameter("first-activation", () =>
        {
            firstReads++;
            return "synthetic-first-activation";
        }, secret: true);
        var last = builder.AddParameter("last-activation", () =>
        {
            lastReads++;
            return "synthetic-last-activation";
        }, secret: true);
        var localStack = builder.AddLocalStack().WithAuthToken(first).WithAuthToken(last);
        await using var app = builder.Build();

        await StartNormally(app, localStack.Resource);
        var environment = await EvaluateEnvironment(builder, localStack.Resource);

        await Assert.That(environment).ContainsKey("LOCALSTACK_AUTH_TOKEN");
        await Assert.That(environment["LOCALSTACK_AUTH_TOKEN"]).IsSameReferenceAs(last.Resource);
        await Assert.That(firstReads).IsEqualTo(0);
        await Assert.That(lastReads).IsEqualTo(0);
        await Assert.That(trap.Reads).IsEqualTo(0);
    }

    [Test]
    public async Task Enabled_Emulator_Rejects_A_Null_Activation_Parameter()
    {
        var builder = CreateRunBuilder();
        var localStack = builder.AddLocalStack().WithLegacyRuntime();

        var error = await Assert.That(() => localStack.WithAuthToken(null!)).ThrowsExactly<ArgumentNullException>();

        await Assert.That(error!.ParamName).IsEqualTo("authToken");
        await using var app = builder.Build();
        await StartNormally(app, localStack.Resource);
        await Assert.That(await EvaluateEnvironment(builder, localStack.Resource)).DoesNotContainKey("LOCALSTACK_AUTH_TOKEN");
    }

    [Test]
    [Arguments(true, null)]
    [Arguments(false, null)]
    [Arguments(true, "synthetic-raw-token")]
    [Arguments(false, "synthetic-raw-token")]
    public async Task Late_Custom_Image_Does_Not_Require_A_Token_But_Keeps_A_Raw_One(bool useRegistry, string? token)
    {
        var builder = CreateRunBuilder();
        var localStack = builder.AddLocalStack();
        builder.Eventing.Subscribe<BeforeStartEvent>((_, _) =>
        {
            if (useRegistry)
            {
                localStack.WithImageRegistry("mirror.example");
            }
            else
            {
                localStack.WithImageTag("custom-tag");
            }

            if (token is not null)
            {
                localStack.WithEnvironment("LOCALSTACK_AUTH_TOKEN", token);
            }

            return Task.CompletedTask;
        });
        await using var app = builder.Build();

        await StartNormally(app, localStack.Resource);
        var environment = await EvaluateEnvironment(builder, localStack.Resource);

        await Assert.That(environment.GetValueOrDefault("LOCALSTACK_AUTH_TOKEN") as string).IsEqualTo(token);
        await Assert.That(builder.Resources.OfType<ParameterResource>()).IsEmpty();
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task Legacy_Preset_Renders_The_Same_Reference_With_Or_Without_An_Explicit_Legacy_Tag(bool setTag)
    {
        var builder = CreateRunBuilder();
        var localStack = builder.AddLocalStack();
        if (setTag)
        {
            localStack.WithImageTag(LocalStackContainerImageTags.LegacyTag);
        }

        localStack.WithLegacyRuntime();
        await using var app = builder.Build();

        await StartNormally(app, localStack.Resource);
        var environment = await EvaluateEnvironment(builder, localStack.Resource);

        await Assert.That(localStack.Resource.TryGetContainerImageName(out var reference)).IsTrue();
        await Assert.That(reference).IsEqualTo(
            $"{LocalStackContainerImageTags.Registry}/{LocalStackContainerImageTags.Image}:{LocalStackContainerImageTags.LegacyTag}");
        await Assert.That(environment).DoesNotContainKey("LOCALSTACK_AUTH_TOKEN");
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task Activation_Callback_Is_Added_Once_Across_Restarts(bool configured)
    {
        var builder = CreateRunBuilder(configured ? "synthetic-configured" : null);
        var localStack = builder.AddLocalStack();
        await using var app = builder.Build();
        await PublishBeforeStart(app);
        var beforeStart = localStack.Resource.Annotations.OfType<EnvironmentCallbackAnnotation>().Count();

        await AllocateEndpoints(app, localStack.Resource);

        await AllocateEndpoints(app, localStack.Resource);
        await StartResource(app, localStack.Resource);
        await AllocateEndpoints(app, localStack.Resource);
        await StartResource(app, localStack.Resource);
        await StartResource(app, localStack.Resource);

        await Assert.That(localStack.Resource.Annotations.OfType<EnvironmentCallbackAnnotation>().Count()).IsEqualTo(beforeStart + 1);
    }

    [Test]
    public async Task Configured_Activation_Stays_Separate_From_The_Aws_Identity_And_Workload()
    {
        var builder = CreateRunBuilder("synthetic-token");
        var localStack = builder.AddLocalStack("localstack",
            options => options.WithRegion("eu-central-1").WithCredentials("synthetic-id", "synthetic-key", "synthetic-session"));
        var worker = builder.AddResource(new ExecutableResource("worker", "not-run", ".")).WithReference(localStack)
            .WithAwsConnectionStyle(AwsConnectionStyle.LocalStackClient);
        var endpoint = localStack.Resource.Annotations.OfType<EndpointAnnotation>().Single();
        endpoint.AllAllocatedEndpoints.AddOrUpdateAllocatedEndpoint(KnownNetworkIdentifiers.LocalhostNetwork,
            new AllocatedEndpoint(endpoint, "localhost", 12345, EndpointBindingMode.SingleAddress,
                targetPortExpression: null, networkId: KnownNetworkIdentifiers.LocalhostNetwork));
        await using var app = builder.Build();

        await AwsBridgeTests.PublishBeforeStartAsync(app);
        var variables = await LocalStackEndpointEnvironmentEvaluator.EvaluateAsync(worker.Resource,
            builder.ExecutionContext, worker.Resource, KnownNetworkIdentifiers.LocalhostNetwork);

        await Assert.That(variables).DoesNotContainKey("LOCALSTACK_AUTH_TOKEN");
        await Assert.That(variables).DoesNotContainKey("ConnectionStrings__localstack");
        await Assert.That(variables.Values.Any(value => value.Contains("synthetic-token", StringComparison.Ordinal))).IsFalse();
        await Assert.That(variables.Keys.Count(key => key.StartsWith("LocalStack__", StringComparison.Ordinal))).IsEqualTo(8);
        await Assert.That(variables["LocalStack__Session__RegionName"]).IsEqualTo("eu-central-1");
        await Assert.That(variables["LocalStack__Config__LocalStackHost"]).IsEqualTo("localhost");
        await Assert.That(variables["LocalStack__Config__EdgePort"]).IsEqualTo("12345");
        await Assert.That(variables["LocalStack__Config__UseSsl"]).IsEqualTo("False");
        await Assert.That(variables).DoesNotContainKey("LocalStack__Config__UseLegacyPorts");
        await Assert.That(variables["LocalStack__UseLocalStack"]).IsEqualTo("True");
        await Assert.That(Equals(variables["LocalStack__Session__AwsAccessKeyId"], "synthetic-id")).IsTrue();
        await Assert.That(Equals(variables["LocalStack__Session__AwsAccessKey"], "synthetic-key")).IsTrue();
        await Assert.That(Equals(variables["LocalStack__Session__AwsSessionToken"], "synthetic-session")).IsTrue();
        await Assert.That(localStack.Resource.Identity.AccessKeyId == "synthetic-id").IsTrue();
        await Assert.That(localStack.Resource.Identity.SecretAccessKey == "synthetic-key").IsTrue();
        await Assert.That(localStack.Resource.Identity.SessionToken == "synthetic-session").IsTrue();
    }

    [Test]
    public async Task Caller_Parameter_Is_Bound_Without_Resolution()
    {
        var builder = CreateRunBuilder();
        var trap = new TokenReadTrapProvider();
        builder.Configuration.Sources.Add(new TokenReadTrapSource(trap));
        var reads = 0;
        var parameter = builder.AddParameter("caller-activation", () =>
        {
            reads++;
            throw new InvalidOperationException("The parameter provider was called.");
        }, secret: true);
        var localStack = builder.AddLocalStack().WithAuthToken(parameter);
        await using var app = builder.Build();

        await PublishBeforeStart(app);
        await PublishBeforeStart(app);
        await AllocateEndpoints(app, localStack.Resource);
        await StartResource(app, localStack.Resource);
        var environment = await EvaluateEnvironment(builder, localStack.Resource);
        var dependencies = await localStack.Resource.GetResourceDependenciesAsync(builder.ExecutionContext);

        await Assert.That(ReferenceEquals(environment["LOCALSTACK_AUTH_TOKEN"], parameter.Resource)).IsTrue();
        await Assert.That(dependencies).Contains(parameter.Resource);
        await Assert.That(builder.Resources.OfType<ParameterResource>().Single()).IsSameReferenceAs(parameter.Resource);
        await Assert.That(reads).IsEqualTo(0);
        await Assert.That(trap.Reads).IsEqualTo(0);

        await Assert.That(async () => { await parameter.Resource.GetValueAsync(CancellationToken.None); })
            .ThrowsExactly<InvalidOperationException>();
        await Assert.That(reads).IsEqualTo(1);
        await Assert.That(trap.Reads).IsEqualTo(0);
    }

    [Test]
    public async Task Non_Secret_Parameter_Is_Rejected()
    {
        var builder = CreateRunBuilder();
        var localStack = builder.AddLocalStack();
        var parameter = builder.AddParameter("public-activation", () => "synthetic-control");

        var error = await Assert.That(() => localStack.WithAuthToken(parameter)).ThrowsExactly<ArgumentException>();

        await Assert.That(error!.ParamName).IsEqualTo("authToken");
        await Assert.That(await EvaluateEnvironment(builder, localStack.Resource)).DoesNotContainKey("LOCALSTACK_AUTH_TOKEN");
    }

    [Test]
    [Arguments(true, null)]
    [Arguments(false, null)]
    [Arguments(true, "synthetic-configured")]
    [Arguments(false, "synthetic-configured")]
    public async Task Legacy_And_Custom_Images_Start_Without_A_Token_And_Keep_A_Provided_One(bool legacy, string? token)
    {
        var builder = CreateRunBuilder(token);
        var localStack = builder.AddLocalStack();
        if (legacy)
        {
            localStack.WithLegacyRuntime();
        }
        else
        {
            localStack.WithImageRegistry("mirror.example");
        }
        await using var app = builder.Build();

        await PublishBeforeStart(app);
        await PublishBeforeStart(app);
        await AllocateEndpoints(app, localStack.Resource);
        await StartResource(app, localStack.Resource);
        var environment = await EvaluateEnvironment(builder, localStack.Resource);
        var image = localStack.Resource.Annotations.OfType<ContainerImageAnnotation>().Single();

        await Assert.That(image.Tag).IsEqualTo(legacy ? LocalStackContainerImageTags.LegacyTag : LocalStackContainerImageTags.Tag);
        if (token is null)
        {
            await Assert.That(environment).DoesNotContainKey("LOCALSTACK_AUTH_TOKEN");
            await Assert.That(builder.Resources.OfType<ParameterResource>()).IsEmpty();
        }
        else
        {
            var parameter = builder.Resources.OfType<ParameterResource>().Single();
            await Assert.That(parameter.Secret).IsTrue();
            await Assert.That(ReferenceEquals(environment["LOCALSTACK_AUTH_TOKEN"], parameter)).IsTrue();
        }
    }

    [Test]
    public async Task Effective_Current_Image_Requires_Activation_Even_After_Legacy_Preset()
    {
        var builder = CreateRunBuilder();
        var localStack = builder.AddLocalStack().WithLegacyRuntime().WithImageTag(LocalStackContainerImageTags.Tag);
        await using var app = builder.Build();

        await PublishBeforeStart(app);
        await AllocateEndpoints(app, localStack.Resource);
        await StartResource(app, localStack.Resource);
        var error = await Assert.That(async () => { await EvaluateEnvironment(builder, localStack.Resource); }).ThrowsExactly<DistributedApplicationException>();

        await Assert.That(error!.Message).Contains(localStack.Resource.Name).And.Contains("LOCALSTACK_AUTH_TOKEN");
    }

    [Test]
    public async Task Publish_Mode_Creates_No_Activation_Parameter()
    {
        var builder = TestApplicationBuilder.CreateBuilder(["--AppHost:Operation=publish"]);
        var trap = new TokenReadTrapProvider();
        builder.Configuration.Sources.Add(new TokenReadTrapSource(trap));
        var input = builder.AddParameter("caller-input", () => throw new InvalidOperationException("Unexpected resolution."), secret: true);
        var localStack = builder.AddLocalStack().WithAuthToken(input).WithEnvironment("KEEP", "synthetic-keep");
        await using var app = builder.Build();

        await PublishBeforeStart(app);
        await AllocateEndpoints(app, localStack.Resource);
        await StartResource(app, localStack.Resource);
        var environment = await EvaluateEnvironment(builder, localStack.Resource);

        await Assert.That(builder.Resources.OfType<ParameterResource>().Single()).IsSameReferenceAs(input.Resource);
        await Assert.That(trap.Reads).IsEqualTo(0);
        await Assert.That(environment).DoesNotContainKey("LOCALSTACK_AUTH_TOKEN");
        await Assert.That(environment["KEEP"]).IsEqualTo("synthetic-keep");
    }

    [Test]
    public async Task Disabled_Does_Not_Read_Token_Or_Create_Parameter()
    {
        var builder = CreateRunBuilder();
        var trap = new TokenReadTrapProvider();
        builder.Configuration.Sources.Add(new TokenReadTrapSource(trap));
        var localStack = builder.AddLocalStack(configure: options => options.WithEnabled(false));
        var returned = localStack.WithAuthToken(null!);
        await using var app = builder.Build();

        await PublishBeforeStart(app);

        await Assert.That(returned).IsSameReferenceAs(localStack);
        await Assert.That(localStack.Resource.IsEnabled).IsFalse();
        await Assert.That(localStack.Resource.Annotations).IsEmpty();
        await Assert.That(trap.Reads).IsEqualTo(0);
        await Assert.That(builder.Resources.OfType<ParameterResource>()).IsEmpty();
    }

    private static IDistributedApplicationBuilder CreateRunBuilder(string? token = null)
    {
        var builder = TestApplicationBuilder.CreateBuilder([]);
        builder.Configuration["DcpPublisher:CliPath"] = "model-only-dcp";
        builder.Configuration["DcpPublisher:DashboardPath"] = "model-only-dashboard";
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["LOCALSTACK_AUTH_TOKEN"] = token,
        });
        return builder;
    }

    private static async Task PublishBeforeStart(DistributedApplication app)
    {
        await app.Services.GetRequiredService<IDistributedApplicationEventing>().PublishAsync(
            new BeforeStartEvent(app.Services, app.Services.GetRequiredService<DistributedApplicationModel>()));
        if (app.Services.GetService<LocalStackActivationImageCapture>() is { } capture)
        {
            await capture.StartAsync(CancellationToken.None);
        }
    }

    private const string TooLateGuidance = "a WithEnvironment value set after the package adds this check does not count";

    private static async Task AssertTooLateRawValue(
        IDistributedApplicationBuilder builder, DistributedApplication app, LocalStackResource resource, bool callerOwned)
    {
        if (callerOwned)
        {
            var environment = await EvaluateEnvironment(builder, resource);
            await Assert.That(environment["LOCALSTACK_AUTH_TOKEN"]).IsEqualTo("synthetic-raw-token");
            await Assert.That(await ResourceLog(app, resource)).IsEmpty();
        }
        else
        {
            var error = await Assert.That(async () => { await EvaluateEnvironment(builder, resource); }).ThrowsExactly<DistributedApplicationException>();
            await Assert.That(error!.Message).Contains(TooLateGuidance).And.DoesNotContain("synthetic-raw-token");
        }
    }

    /// <summary>
    /// Publishes a normal start: BeforeStart, endpoint allocation, a ConnectionStringAvailableEvent, then the start event.
    /// The emulator raises no connection-string event of its own; the published event stands for the point in a normal
    /// start where Aspire runs connection-string handlers, for example another resource's, before the start event.
    /// </summary>
    private static async Task StartNormally(DistributedApplication app, LocalStackResource resource)
    {
        await PublishBeforeStart(app);
        await AllocateEndpoints(app, resource);
        await PublishConnectionStringAvailable(app, resource);
        await StartResource(app, resource);
    }

    /// <summary>
    /// Allocates the host endpoint and publishes a ConnectionStringAvailableEvent for the emulator, so a handler can add a
    /// raw value at the point where Aspire runs connection-string handlers on a normal start.
    /// </summary>
    private static Task PublishConnectionStringAvailable(DistributedApplication app, LocalStackResource resource)
    {
        var endpoint = resource.Annotations.OfType<EndpointAnnotation>().Single();
        endpoint.AllAllocatedEndpoints.AddOrUpdateAllocatedEndpoint(KnownNetworkIdentifiers.LocalhostNetwork,
            new AllocatedEndpoint(endpoint, "localhost", 12345, EndpointBindingMode.SingleAddress,
                targetPortExpression: null, networkId: KnownNetworkIdentifiers.LocalhostNetwork));
        return app.Services.GetRequiredService<IDistributedApplicationEventing>().PublishAsync(
            new ConnectionStringAvailableEvent(resource, app.Services));
    }

    /// <summary>Publishes the event Aspire raises once per run after allocating the resource's endpoints, before creating it.</summary>
    private static Task AllocateEndpoints(DistributedApplication app, IResource resource) =>
        app.Services.GetRequiredService<IDistributedApplicationEventing>().PublishAsync(
            new ResourceEndpointsAllocatedEvent(resource, app.Services));

    /// <summary>Publishes the event Aspire raises on every start of the resource, including a restart.</summary>
    private static Task StartResource(DistributedApplication app, IResource resource) =>
        app.Services.GetRequiredService<IDistributedApplicationEventing>().PublishAsync(
            new BeforeResourceStartedEvent(resource, app.Services));

    private static async Task<Dictionary<string, object>> EvaluateEnvironment(
        IDistributedApplicationBuilder builder, LocalStackResource resource)
    {
        // Calls each callback directly, as an uncached evaluation does, in Aspire's annotation order.
        var context = new EnvironmentCallbackContext(builder.ExecutionContext, resource);
        foreach (var annotation in resource.Annotations.OfType<EnvironmentCallbackAnnotation>())
        {
            await annotation.Callback(context);
        }

        return context.EnvironmentVariables;
    }

    /// <summary>Evaluates the environment the way Aspire's container start does first: no logger, optionally cached.</summary>
    private static Task<IReadOnlySet<IResource>> DiscoverDependencies(
        IDistributedApplicationBuilder builder, IResource resource, bool cacheResults = true) =>
        resource.GetResourceDependenciesAsync(builder.ExecutionContext, new ResourceDependencyDiscoveryOptions
        {
            DiscoveryMode = ResourceDependencyDiscoveryMode.DirectOnly,
            CacheAnnotationCallbackResults = cacheResults,
        });

    /// <summary>Reads the lines written so far to the resource's own log.</summary>
    private static async Task<string[]> ResourceLog(DistributedApplication app, IResource resource)
    {
        var logs = app.Services.GetRequiredService<ResourceLoggerService>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
        try
        {
            // The first batch is the backlog of everything logged before the watch started.
            await using var lines = logs.WatchAsync(resource).WithCancellation(timeout.Token).GetAsyncEnumerator();
            if (await lines.MoveNextAsync())
            {
                return [.. lines.Current.Select(static line => line.Content)];
            }
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            // WatchAsync yields no first batch while the backlog is empty.
            return [];
        }

        return [];
    }

    public enum RawTokenForm
    {
        Literal,
        Parameter,
        Expression,
    }

    private sealed class TokenReadTrapSource(TokenReadTrapProvider provider) : IConfigurationSource
    {
        public IConfigurationProvider Build(IConfigurationBuilder builder) => provider;
    }

    private sealed class TokenReadTrapProvider : ConfigurationProvider
    {
        internal const string Value = "synthetic-trap-token";

        internal int Reads { get; private set; }

        public override bool TryGet(string key, out string? value)
        {
            if (string.Equals(key, "LOCALSTACK_AUTH_TOKEN", StringComparison.Ordinal))
            {
                Reads++;
                value = Value;
                return true;
            }

            return base.TryGet(key, out value);
        }
    }
}
