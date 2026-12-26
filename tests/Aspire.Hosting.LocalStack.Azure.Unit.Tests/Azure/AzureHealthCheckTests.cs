using System.Reflection;
using System.Reflection.Emit;

namespace Aspire.Hosting.LocalStack.Azure.Unit.Tests.Azure;

public sealed class AzureHealthCheckTests
{
    private const string NewAzurePackage = "Aspire.Hosting.Azure.NewKind";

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

    /// <summary>Our check asks a question of Storage. On a resource that we do not know it would say nothing, or something wrong.</summary>
    [Test]
    [Arguments("the name", "adopted_check", NewResource.Deployed)]
    [Arguments("the name", "adopted_check", NewResource.DeployedByAnnotation)]
    [Arguments("the name", "adopted_check", NewResource.ChildOfDeployed)]
    [Arguments("the library", "of_a_new_kind", NewResource.Deployed)]
    [Arguments("the library", "of_a_new_kind", NewResource.ChildOfDeployed)]
    public async Task A_Check_That_Nobody_Knows_Stops_The_Start(string because, string name, NewResource kind)
    {
        var check = because == "the library" ? CheckFrom(NewAzurePackage, name) : UserCheck(name);
        await using var app = CreateBuilder(kind, check).Build();

        var error = await Assert.That(() => StartGuardAsync(app)).ThrowsExactly<DistributedApplicationException>();

        await Assert.That(error!.Message)
            .Contains("'adopted' runs on the Azure emulator 'floci-az'").And.Contains($"'{name}' comes from ")
            .And.Contains(because == "the library" ? $"'{NewAzurePackage}' and could sign in to real Azure. Use a newer version" : $"give it another name than '{name}'");
    }

    /// <summary>
    /// Our check would ask Kusto a question of Storage. The two types have the names of Aspire's own, because its package is only a preview and brings
    /// a library with a known vulnerability. So this shows what happens to a type with this name, and not that Aspire still has it.
    /// </summary>
    [Test]
    [Arguments("kusto")]
    [Arguments("kusto-database")]
    public async Task The_Checks_Of_Kusto_Stop_The_Start(string name)
    {
        var builder = AzureTestApplicationBuilder.CreateRunBuilder();
        var cluster = new AzureKustoClusterResource("kusto");
        IResource[] resources = [cluster, new AzureKustoReadWriteDatabaseResource("kusto-database", cluster)];
        foreach (var resource in resources.Select(builder.AddResource))
        {
            if (resource.Resource.Name == name)
            {
                resource.WithHealthCheck($"{name}_check");
            }
        }

        builder.Services.AddHealthChecks().Add(UserCheck($"{name}_check"));
        builder.AddFlociForAzure("floci-az");
        await using var app = builder.Build();

        var error = await Assert.That(() => StartGuardAsync(app)).ThrowsExactly<DistributedApplicationException>();

        await Assert.That(error!.Message).StartsWith($"'{name}' runs on the Azure emulator 'floci-az', but its health check '{name}_check' ");
    }

    /// <summary>Foundry Local is such a program on the machine: only the account is marked, and the model below it has a check too.</summary>
    [Test]
    [Arguments("mine", NewResource.Deployed, true)]
    [Arguments("mine", NewResource.Deployed, true, "Aspire.Hosting.AzureDemo.AppHost")]
    [Arguments("adopted_check", NewResource.ProgramOnTheMachine, true)]
    [Arguments("adopted_check", NewResource.ChildOfProgramOnTheMachine, true)]
    [Arguments("adopted_check", NewResource.Deployed, false)]
    public async Task A_Check_Stays_When_The_Name_Is_The_Users_Or_Aspire_Runs_The_Resource_Itself_Or_The_Emulator_Is_Off(string name, NewResource kind, bool isEnabled, string? library = null)
    {
        library ??= kind == NewResource.ProgramOnTheMachine ? NewAzurePackage : null;
        var check = library is null ? UserCheck(name) : CheckFrom(library, name);
        await using var app = CreateBuilder(kind, check, isEnabled).Build();

        await StartGuardAsync(app);

        await Assert.That(app.Services.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value.Registrations).Contains(check);
    }

    [Test]
    public async Task A_Resource_That_Also_Uses_The_Check_Of_Blobs_Gets_The_Replaced_One()
    {
        var builder = AzureTestApplicationBuilder.CreateRunBuilder();
        var storage = builder.AddAzureStorage("storage");
        storage.AddBlobs("blobs");
        storage.AddTables("tables").WithHealthCheck("blobs_check");
        builder.AddFlociForAzure("floci-az");
        await using var app = builder.Build();

        await StartGuardAsync(app);

        var shared = app.Services.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value.Registrations.Single(static registration => registration.Name == "blobs_check");
        await Assert.That(shared.Factory(app.Services)).IsTypeOf<AdoptedStorageChildHealthCheck>();
    }

    private static IDistributedApplicationBuilder CreateBuilder(NewResource kind, HealthCheckRegistration check, bool isEnabled = true)
    {
        var builder = AzureTestApplicationBuilder.CreateRunBuilder();
        var isChild = kind is NewResource.ChildOfDeployed or NewResource.ChildOfProgramOnTheMachine;
        var deployed = new AzureBicepResource(isChild ? "account" : "adopted", templateString: string.Empty);

        if (kind is NewResource.ProgramOnTheMachine or NewResource.ChildOfProgramOnTheMachine)
        {
            deployed.Annotations.Add(new EmulatorResourceAnnotation());
        }

        IResource adopted = deployed;

        if (isChild)
        {
            builder.AddResource(deployed);
            adopted = new ChildOfNewResource("adopted", deployed);
        }
        else if (kind == NewResource.DeployedByAnnotation)
        {
            adopted = new ExecutableResource("adopted", "not-run", ".") { Annotations = { new AzureBicepResourceAnnotation(deployed) } };
        }

        builder.AddResource(adopted).WithHealthCheck(check.Name);
        builder.Services.AddHealthChecks().Add(check);
        builder.AddFlociForAzure("floci-az", options => options.WithEnabled(isEnabled));
        return builder;
    }

    private static HealthCheckRegistration UserCheck(string name) => new(name, static _ => throw new InvalidOperationException("Not asked"), null, null);

    /// <summary>Only Aspire's Kusto package creates a check itself, and it brings a library with a known vulnerability. So this makes such a library.</summary>
    private static HealthCheckRegistration CheckFrom(string library, string name)
    {
        var type = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName(library), AssemblyBuilderAccess.Run)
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

    /// <summary>The ways in which a resource that we have never seen can stand in the model.</summary>
    public enum NewResource
    {
        Deployed,
        DeployedByAnnotation,
        ChildOfDeployed,
        ProgramOnTheMachine,
        ChildOfProgramOnTheMachine,
    }

    private sealed class AzureKustoClusterResource(string name) : AzureBicepResource(name, templateString: string.Empty);

    private sealed class AzureKustoReadWriteDatabaseResource(string name, AzureBicepResource parent) : Resource(name), IResourceWithParent<AzureBicepResource>
    {
        public AzureBicepResource Parent => parent;
    }

    private sealed class ChildOfNewResource(string name, AzureBicepResource parent) : Resource(name), IResourceWithParent<AzureBicepResource>
    {
        public AzureBicepResource Parent => parent;
    }
}
