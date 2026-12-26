using System.Reflection;
using System.Reflection.Emit;

namespace Aspire.Hosting.LocalStack.Azure.Unit.Tests.Azure;

public sealed class AzureHealthCheckTests
{
    [Test]
    [Arguments("blobs", true)]
    [Arguments("container", true)]
    [Arguments("queues", true)]
    [Arguments("queue", true)]
    [Arguments("blobs", true, true)]
    [Arguments("tables", false)]
    public async Task Only_The_Checks_Of_Aspire_Are_Replaced(string child, bool isReplaced, bool isFromUnknownLibrary = false)
    {
        var builder = AzureTestApplicationBuilder.CreateRunBuilder();
        var storage = builder.AddAzureStorage("storage");
        storage.AddBlobs("blobs");
        storage.AddBlobContainer("container");
        storage.AddQueues("queues");
        storage.AddQueue("queue");
        builder.Services.AddHealthChecks().AddCheck("tables-of-mine", static () => HealthCheckResult.Healthy());
        storage.AddTables("tables").WithHealthCheck("tables-of-mine");
        builder.AddFlociForAzure("floci-az");

        if (isFromUnknownLibrary)
        {
            builder.Services.Configure<HealthCheckServiceOptions>(static options =>
            {
                foreach (var registration in options.Registrations)
                {
                    registration.Factory = static _ => throw new InvalidOperationException("Not replaced");
                }
            });
        }

        await using var app = builder.Build();

        var registrations = app.Services.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value.Registrations;

        var name = child == "tables" ? "tables-of-mine" : $"{child}_check";
        var check = registrations.Single(registration => registration.Name == name).Factory(app.Services);
        await Assert.That(check is AdoptedStorageChildHealthCheck).IsEqualTo(isReplaced);
    }

    /// <summary>The library of the check decides. So the check of a type that we have never seen is replaced too, whatever its name.</summary>
    [Test]
    [Arguments("cluster_check")]
    [Arguments("cluster_of_a_new_kind")]
    public async Task A_Check_From_An_Azure_Package_Of_Aspire_Is_Replaced_On_A_Resource_That_Nobody_Knows(string name)
    {
        var builder = CreateBuilderWithNewResource(name, CheckFromAspire(name));
        await using var app = builder.Build();

        var registrations = app.Services.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value.Registrations;

        await Assert.That(registrations.Single(registration => registration.Name == name).Factory(app.Services)).IsTypeOf<AdoptedStorageChildHealthCheck>();
        await StartGuardAsync(app);
    }

    [Test]
    public async Task An_Unknown_Check_With_The_Name_That_Aspire_Gives_Stops_The_Start()
    {
        var builder = CreateBuilderWithNewResource("cluster_check", new HealthCheckRegistration("cluster_check", static _ => throw new InvalidOperationException("Not asked"), null, null));
        await using var app = builder.Build();

        var error = await Assert.That(() => StartGuardAsync(app)).ThrowsExactly<DistributedApplicationException>();

        await Assert.That(error!.Message)
            .Contains("'cluster'").And.Contains("'floci-az'").And.Contains("'cluster_check'")
            .And.Contains("'Aspire.Hosting.LocalStack.Azure.Unit.Tests'")
            .And.Contains("give it another name than 'cluster_check'");
    }

    [Test]
    [Arguments("mine", false, true)]
    [Arguments("cluster_check", true, true)]
    [Arguments("cluster_check", false, false)]
    public async Task A_Check_Stays_When_The_Name_Is_The_Users_Or_Aspire_Runs_The_Resource_Itself_Or_The_Emulator_Is_Off(string name, bool runsOnTheMachine, bool isEnabled)
    {
        var builder = CreateBuilderWithNewResource(name, new HealthCheckRegistration(name, static _ => throw new InvalidOperationException("Not asked"), null, null),
            runsOnTheMachine, isEnabled);
        await using var app = builder.Build();

        await StartGuardAsync(app);

        await Assert.That(() => app.Services.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value.Registrations
            .Single(registration => registration.Name == name).Factory(app.Services)).Throws<InvalidOperationException>().WithMessage("Not asked", StringComparison.Ordinal);
    }

    /// <summary>A model on Foundry Local has a check from Aspire, and only the account above it is marked as running on the machine.</summary>
    [Test]
    public async Task The_Check_Of_A_Child_Stays_When_Aspire_Runs_Its_Parent_Itself()
    {
        var builder = CreateBuilderWithNewResource("mine", new HealthCheckRegistration("mine", static _ => throw new InvalidOperationException("Not asked"), null, null), runsOnTheMachine: true);
        var cluster = (AzureBicepResource)builder.Resources.Single(static resource => resource.Name == "cluster");
        builder.AddResource(new ChildOfNewResource("child", cluster)).WithHealthCheck("child_check");
        builder.Services.AddHealthChecks().AddCheck("child_check", static () => HealthCheckResult.Healthy());
        await using var app = builder.Build();

        await Assert.That(() => StartGuardAsync(app)).ThrowsNothing();
    }

    private static IDistributedApplicationBuilder CreateBuilderWithNewResource(
        string checkName, HealthCheckRegistration check, bool runsOnTheMachine = false, bool isEnabled = true)
    {
        var builder = AzureTestApplicationBuilder.CreateRunBuilder();
        var cluster = builder.AddResource(new AzureBicepResource("cluster", templateString: string.Empty)).WithHealthCheck(checkName);
        builder.Services.AddHealthChecks().Add(check);
        builder.AddFlociForAzure("floci-az", options => options.WithEnabled(isEnabled));

        if (runsOnTheMachine)
        {
            cluster.WithAnnotation(new EmulatorResourceAnnotation());
        }

        return builder;
    }

    /// <summary>Only Aspire's Kusto package creates a check itself, and it brings a library with a known vulnerability. So this makes such a library.</summary>
    private static HealthCheckRegistration CheckFromAspire(string name)
    {
        var type = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("Aspire.Hosting.Azure.NewKind"), AssemblyBuilderAccess.Run)
            .DefineDynamicModule("NewKind").DefineType("Checks");
        var create = type.DefineMethod("Create", MethodAttributes.Public | MethodAttributes.Static, typeof(IHealthCheck), [typeof(IServiceProvider)]);
        create.GetILGenerator().Emit(OpCodes.Ldnull);
        create.GetILGenerator().Emit(OpCodes.Ret);
        return new HealthCheckRegistration(name, type.CreateType().GetMethod("Create")!.CreateDelegate<Func<IServiceProvider, IHealthCheck>>(), null, null);
    }

    private static async Task StartGuardAsync(DistributedApplication app)
    {
        await AzureTestApplicationBuilder.PublishBeforeStartAsync(app);
        await (app.Services.GetService<AzurePreOrchestratorGuard>()?.StartAsync(CancellationToken.None) ?? Task.CompletedTask);
    }

    private sealed class ChildOfNewResource(string name, AzureBicepResource parent) : Resource(name), IResourceWithParent<AzureBicepResource>
    {
        public AzureBicepResource Parent => parent;
    }
}
