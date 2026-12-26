using Aspire.Hosting.LocalStack.LocalStack;
using Aspire.Hosting.LocalStack.Shared;

namespace Aspire.Hosting.LocalStack.Integration.Tests.TestInfrastructure;

public sealed class RuntimeTestConfigurationTests
{
    [Test]
    public async Task Selector_Defaults_To_Current_And_Rejects_Unknown()
    {
        var configuration = RuntimeTestConfiguration.Read(null, LocalStackRuntimeCatalog.Production);

        await Assert.That(configuration.Profile).IsEqualTo(RuntimeTestProfile.Current);
        await Assert.That(configuration.ExpectedImage.Registry).IsEqualTo(LocalStackContainerImageTags.Registry);
        await Assert.That(configuration.ExpectedImage.Image).IsEqualTo(LocalStackContainerImageTags.Image);
        await Assert.That(configuration.ExpectedImage.Tag).IsEqualTo(LocalStackContainerImageTags.Tag);
        await Assert.That(configuration.ExpectedImage.Digest).IsNull();
        foreach (var invalid in new[] { "", " ", "CURRENT", "unknown" })
        {
            await Assert.That(() => RuntimeTestConfiguration.Read(invalid, LocalStackRuntimeCatalog.Production)).ThrowsExactly<ArgumentException>();
        }
    }

    [Test]
    public async Task Legacy_Uses_Preset_Not_RawOverride()
    {
        var configuration = RuntimeTestConfiguration.Read("legacy", LocalStackRuntimeCatalog.Production);
        var args = configuration.CreateAppHostArguments();
        var builder = DistributedApplication.CreateBuilder([]);
        var localStack = builder.AddLocalStack(configure: hosting => hosting.WithEnabled(true));
        var returned = configuration.ConfigureContainer(localStack);

        await Assert.That(returned).IsSameReferenceAs(localStack);
        await Assert.That(args).Contains("Aspire:Hosting:LocalStack:Enabled=true");
        await Assert.That(args).Contains("Playground:LocalStack:UseLegacy=true");
        await Assert.That(localStack).IsNotNull();
        await Assert.That(RuntimeTestConfiguration.ReadEffectiveImage(localStack.Resource)).IsEqualTo(configuration.ExpectedImage);
    }

    [Test]
    public async Task Expected_Image_Comes_From_The_Supplied_Catalog()
    {
        var directory = Directory.CreateTempSubdirectory("runtime-oracle-");
        try
        {
            var catalog = LocalStackRuntimeCatalog.Production with
            {
                Current = new LocalStackRuntimeImage("registry.example", "team/emulator", "qualified-test", null),
            };
            var configuration = RuntimeTestConfiguration.Read("current", catalog, directory.FullName);

            await Assert.That(configuration.ExpectedImage.Registry).IsEqualTo("registry.example");
            await Assert.That(configuration.ExpectedImage.Image).IsEqualTo("team/emulator");
            await Assert.That(configuration.ExpectedImage.Tag).IsEqualTo("qualified-test");
            await Assert.That(configuration.ExpectedImage.Digest).IsNull();
            await Assert.That(configuration.OutputDirectory).IsEqualTo(directory.FullName);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Test]
    public async Task Selected_Runtime_Should_Match_Qualified_Identity_And_Write_Unique_Receipts()
    {
        var directory = Directory.CreateTempSubdirectory("runtime-receipts-");
        try
        {
            var configuration = RuntimeTestConfiguration.Read("legacy", LocalStackRuntimeCatalog.Production, directory.FullName);
            var builder = DistributedApplication.CreateBuilder([]);
            var localStack = configuration.ConfigureContainer(builder.AddLocalStack(configure: hosting => hosting.WithEnabled(true)));
            await Assert.That(localStack).IsNotNull();

            var actual = RuntimeTestConfiguration.ReadEffectiveImage(localStack.Resource);
            var first = await configuration.WriteModelImageReceiptAsync(localStack.Resource, "pure-model", directory.FullName);
            var second = await configuration.WriteModelImageReceiptAsync(localStack.Resource, "pure-model", directory.FullName);
            using var document = JsonDocument.Parse(await File.ReadAllTextAsync(first));

            await Assert.That(actual).IsEqualTo(configuration.ExpectedImage);
            await Assert.That(first).IsNotEqualTo(second);
            await Assert.That(document.RootElement.GetProperty("runtime_id").GetString()).IsEqualTo("legacy");
            await Assert.That(document.RootElement.GetProperty("scenario_group").GetString()).IsEqualTo("pure-model");
            var image = document.RootElement.GetProperty("image");
            await Assert.That(image.GetProperty("registry").GetString()).IsEqualTo(LocalStackContainerImageTags.Registry);
            await Assert.That(image.GetProperty("image").GetString()).IsEqualTo(LocalStackContainerImageTags.Image);
            await Assert.That(image.GetProperty("tag").GetString()).IsEqualTo(LocalStackContainerImageTags.LegacyTag);
            await Assert.That(image.GetProperty("digest").GetString()).IsNull();
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Test]
    public async Task Process_Profile_Is_Selected_Once_And_Shared_Without_Mutating_Environment()
    {
        var first = await RuntimeTestConfiguration.ForCurrentProcessAsync();
        var second = await RuntimeTestConfiguration.ForCurrentProcessAsync();

        await Assert.That(second).IsSameReferenceAs(first);
        await Assert.That(Path.IsPathFullyQualified(first.OutputDirectory)).IsTrue();
    }

    [Test]
    public async Task Receipts_Carry_The_Supplied_Execution_Id()
    {
        var directory = Directory.CreateTempSubdirectory("bound-receipts-");
        try
        {
            var configuration = RuntimeTestConfiguration.Read("legacy",
                LocalStackRuntimeCatalog.Production, directory.FullName, executionId: "supplied-execution");
            var builder = DistributedApplication.CreateBuilder([]);
            var localStack = configuration.ConfigureContainer(builder.AddLocalStack(configure: hosting => hosting.WithEnabled(true)));
            var first = await configuration.WriteModelImageReceiptAsync(localStack.Resource, "pure-model", directory.FullName);
            var second = await configuration.WriteModelImageReceiptAsync(localStack.Resource, "pure-model", directory.FullName);
            await Assert.That(first).IsNotEqualTo(second);
            foreach (var path in new[] { first, second })
            {
                using var document = JsonDocument.Parse(await File.ReadAllTextAsync(path));
                var receipt = document.RootElement;
                await Assert.That(receipt.GetProperty("schema_version").GetInt32()).IsEqualTo(2);
                await Assert.That(receipt.GetProperty("execution_id").GetString()).IsEqualTo("supplied-execution");
                await Assert.That(receipt.GetProperty("runtime_id").GetString()).IsEqualTo("legacy");
                await Assert.That(receipt.GetProperty("scenario_group").GetString()).IsEqualTo("pure-model");
                var image = receipt.GetProperty("image");
                await Assert.That(image.GetProperty("registry").GetString()).IsEqualTo(configuration.ExpectedImage.Registry);
                await Assert.That(image.GetProperty("image").GetString()).IsEqualTo(configuration.ExpectedImage.Image);
                await Assert.That(image.GetProperty("tag").GetString()).IsEqualTo(configuration.ExpectedImage.Tag);
                await Assert.That(image.GetProperty("digest").GetString()).IsEqualTo(configuration.ExpectedImage.Digest);
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Test]
    [Arguments("current", LocalStackContainerImageTags.Tag)]
    [Arguments("legacy", LocalStackContainerImageTags.LegacyTag)]
    [Timeout(15_000)]
    public async Task Run_Receipt_Checks_The_Resolved_Reference_Against_The_Owned_Tag(string runtime, string tag, CancellationToken cancellationToken)
    {
        var directory = Directory.CreateTempSubdirectory("run-receipt-");
        try
        {
            var configuration = RuntimeTestConfiguration.Read(runtime, LocalStackRuntimeCatalog.Production, directory.FullName);
            var builder = CreateModelBuilder();
            var localStack = configuration.ConfigureContainer(builder.AddLocalStack(configure: hosting => hosting.WithEnabled(true)));
            await using var app = builder.Build();

            var expected = $"{LocalStackContainerImageTags.Registry}/{LocalStackContainerImageTags.Image}:{tag}";
            await Assert.That(Directory.EnumerateFiles(directory.FullName)).IsEmpty();
            await PublishImageAsync(app, localStack.Resource, expected, "test-container-id");
            await configuration.WriteStartedImageReceiptAsync(app, localStack.Resource.Name, "started", cancellationToken);

            await Assert.That(localStack.Resource.TryGetContainerImageName(out var reference)).IsTrue();
            await Assert.That(reference).IsEqualTo(expected);
            var path = Directory.EnumerateFiles(directory.FullName).Single();
            using var receipt = JsonDocument.Parse(await File.ReadAllTextAsync(path, cancellationToken));
            var image = receipt.RootElement.GetProperty("image");
            await Assert.That(image.GetProperty("registry").GetString()).IsEqualTo(LocalStackContainerImageTags.Registry);
            await Assert.That(image.GetProperty("image").GetString()).IsEqualTo(LocalStackContainerImageTags.Image);
            await Assert.That(image.GetProperty("tag").GetString()).IsEqualTo(tag);
            await Assert.That(image.GetProperty("digest").GetString()).IsNull();
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Test]
    public async Task Run_Receipt_Rejects_A_Reference_Without_The_Expected_Registry()
    {
        var directory = Directory.CreateTempSubdirectory("run-receipt-");
        try
        {
            var configuration = RuntimeTestConfiguration.Read("legacy", LocalStackRuntimeCatalog.Production, directory.FullName);
            var builder = CreateModelBuilder();
            var localStack = configuration.ConfigureContainer(builder.AddLocalStack(configure: hosting => hosting.WithEnabled(true)));
            await using var app = builder.Build();

            // The annotation reader normalizes an unset registry to Docker Hub; the rendered reference does not.
            localStack.WithImageRegistry(null);
            var unqualified = $"{LocalStackContainerImageTags.Image}:{LocalStackContainerImageTags.LegacyTag}";
            await PublishImageAsync(app, localStack.Resource, unqualified, "test-container-id");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var error = await Assert.That(async () =>
                { await configuration.WriteStartedImageReceiptAsync(app, localStack.Resource.Name, "started", timeout.Token); })
                .ThrowsExactly<InvalidOperationException>();
            await Assert.That(error!.Message).Contains("Expected Aspire to resolve");
            await Assert.That(Directory.EnumerateFiles(directory.FullName)).IsEmpty();
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Test]
    [NotInParallel("IntegrationTests")]
    [Timeout(120_000)]
    public async Task Run_Receipt_Rejects_An_Unqualified_Dcp_Image_Even_If_Allocation_Restores_The_Registry(CancellationToken cancellationToken)
    {
        var directory = Directory.CreateTempSubdirectory("run-receipt-");
        try
        {
            var configuration = RuntimeTestConfiguration.Read("legacy", LocalStackRuntimeCatalog.Production, directory.FullName);
            await using var builder = await configuration.CreateTestAppHostAsync(cancellationToken);
            builder.Configuration[LocalStackActivation.AuthToken] = "";
            var localStack = configuration.ConfigureContainer(builder.AddLocalStack(configure: hosting => hosting.WithEnabled(true)));
            localStack.WithImageRegistry(null);
            builder.Eventing.Subscribe<ResourceEndpointsAllocatedEvent>(localStack.Resource, (_, _) =>
            {
                localStack.WithImageRegistry(LocalStackContainerImageTags.Registry);
                return Task.CompletedTask;
            });
            await using var app = await builder.BuildAsync(cancellationToken);

            await app.StartAsync(cancellationToken);
            var healthy = await app.ResourceNotifications.WaitForResourceHealthyAsync(localStack.Resource.Name, cancellationToken);
            // Check both key names against Aspire's snapshot, not a test-published snapshot.
            var properties = healthy.Snapshot.Properties;
            var containerId = properties.SingleOrDefault(property => property.Name == DcpContainerSnapshotProperties.Id)?.Value as string;
            var actual = properties.SingleOrDefault(property => property.Name == DcpContainerSnapshotProperties.Image)?.Value as string;
            await Assert.That(containerId).IsNotNull().And.IsNotEmpty();
            await Assert.That(actual).IsEqualTo($"{LocalStackContainerImageTags.Image}:{LocalStackContainerImageTags.LegacyTag}");
            var error = await Assert.That(async () =>
                { await configuration.WriteStartedImageReceiptAsync(app, localStack.Resource.Name, "registry-mismatch", cancellationToken); })
                .ThrowsExactly<InvalidOperationException>();
            await Assert.That(error!.Message).Contains($"DCP reported '{actual}'");
            await Assert.That(Directory.EnumerateFiles(directory.FullName)).IsEmpty();
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static IDistributedApplicationBuilder CreateModelBuilder()
    {
        var builder = DistributedApplication.CreateBuilder([]);
        builder.Configuration["DcpPublisher:CliPath"] = "model-only-dcp";
        builder.Configuration["DcpPublisher:DashboardPath"] = "model-only-dashboard";
        return builder;
    }

    private static Task PublishImageAsync(DistributedApplication app, IResource resource, string reference, string containerId) =>
        app.ResourceNotifications.PublishUpdateAsync(resource, snapshot => snapshot with
        {
            State = KnownResourceStates.Running,
            Properties = [new(DcpContainerSnapshotProperties.Image, reference), new(DcpContainerSnapshotProperties.Id, containerId)],
        });
}
