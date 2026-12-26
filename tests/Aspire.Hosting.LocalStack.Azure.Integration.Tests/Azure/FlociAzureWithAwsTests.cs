using System.Reflection;
using Amazon.Runtime;
using Amazon.SQS;
using Aspire.Hosting.AWS.CloudFormation;
using Aspire.Hosting.Azure;
using Aspire.Hosting.Dotnet;
using Aspire.Hosting.LocalStack.Azure.Integration.Tests.TestInfrastructure;
using Aspire.Hosting.Testing;
using Azure.Storage;

namespace Aspire.Hosting.LocalStack.Azure.Integration.Tests.Azure;

/// <summary>Runs the sample in <c>playground/sqs-to-blob</c>, and its app a second time in a container.</summary>
public sealed class FlociAzureWithAwsTests
{
    private const string ContainerQueue = "container-queue";

    [Test]
    [Arguments("localstack")]
    [Arguments("floci")]
    public async Task Sqs_Messages_Become_Azure_Blobs_On_The_Machine_And_In_A_Container(string awsEmulator)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        var ct = timeout.Token;
        // One case always runs with Floci's own certificate, the other with the developer certificate where the machine trusts it.
        var (builder, project, blobs) = await CreateSampleAsync(awsEmulator, $"ASPIRE_DEVELOPER_CERTIFICATE_DEFAULT_HTTPS_TERMINATION={awsEmulator is "floci"}", ct);
        await using var builderLifetime = builder;
        var floci = builder.Resources.OfType<FlociAzureResource>().Single();

        await using var app = await builder.BuildAsync(ct);
        await app.StartAsync(ct);

        await AssertShowsWhatItIsAsync(app, awsEmulator, awsEmulator is "floci" ? "Floci for AWS" : "LocalStack for AWS", ct);
        await AssertShowsWhatItIsAsync(app, floci.Name, "Floci for Azure", ct);
        using var served = X509Certificate2.CreateFromPem(await FlociAzureCaTrust.FetchCaCertificatePemAsync(floci.PrimaryEndpoint.Port, ct));
        await Assert.That(served.Subject).IsEqualTo(FlociAzureDeveloperCertificate.IsUsed(floci, app.Services) ? "CN=localhost" : "CN=floci-az-ca");

        var sent = await SendToBothAppsAsync(app, awsEmulator, ct);

        await app.ResourceNotifications.WaitForResourceHealthyAsync(project.Resource.Name, ct);
        var command = await app.Services.GetRequiredService<ResourceCommandService>().ExecuteCommandAsync(project.Resource, "send-message", ct);
        await Assert.That(command.Success).IsTrue();

        var archived = await ReadBlobsAsync(floci, blobs.Resource.Parent, count: 3, ct);

        await Assert.That(archived).Contains(sent[0]).And.Contains(sent[1]);
        await Assert.That(archived.Except(sent, StringComparer.Ordinal).Single()).StartsWith("Hello, it is ");
    }

    /// <summary>The AppHost of the sample, with its app a second time in a container.</summary>
    internal static async Task<SqsToBlobSample> CreateSampleAsync(string awsEmulator, string setting, CancellationToken ct)
    {
        var builder = await DistributedApplicationTestingBuilder.CreateAsync<Projects.LocalStack_SqsToBlob_AppHost>(
            new DistributedApplicationTestingBuilderOptions { EnableDashboard = false },
            [$"Playground:Emulator={awsEmulator}", "Playground:LocalStack:UseLegacy=true", setting],
            ct);
        var blobs = builder.CreateResourceBuilder(builder.Resources.OfType<AzureBlobStorageResource>().Single());

        // A queue of its own, because two readers of one queue take each other's messages.
        var containerQueue = builder.AddAWSCloudFormationTemplate(ContainerQueue, Path.Combine(builder.AppHostDirectory, "queue.template"));
        KeepAwayFromRealClouds(builder.AddContainer("archiver-container", AzureDockerProcess.ContainerDotnetRuntimeImage))
            .WithBindMount(Metadata("ArchiverOutput"), "/app", isReadOnly: true)
            .WithArgs("dotnet", "/app/LocalStack.SqsToBlob.Archiver.dll")
            .WithReference(containerQueue)
            .WithReference(blobs);
        var project = KeepAwayFromRealClouds(builder.CreateResourceBuilder(builder.Resources.OfType<DotnetProjectResource>().Single()));
        return new SqsToBlobSample(builder, project, blobs);
    }

    internal static async Task<string[]> SendToBothAppsAsync(DistributedApplication app, string awsEmulator, CancellationToken ct)
    {
        using var sqs = new AmazonSQSClient(new BasicAWSCredentials("test", "test"), new AmazonSQSConfig
        {
            ServiceURL = app.GetEndpoint(awsEmulator, "http").AbsoluteUri,
            AuthenticationRegion = "us-west-2",
        });
        string[] sent = [$"for the project: ğüşİ {Guid.NewGuid()}", $"for the container: ğüşİ {Guid.NewGuid()}"];
        var projectQueue = await QueueUrlAsync(app, "queue", ct);
        await sqs.SendMessageAsync(projectQueue, sent[0], ct);
        var containerQueue = await QueueUrlAsync(app, ContainerQueue, ct);
        await sqs.SendMessageAsync(containerQueue, sent[1], ct);
        return sent;
    }

    /// <summary>The version comes from the running emulator, and has to be the one of its image.</summary>
    private static async Task AssertShowsWhatItIsAsync(DistributedApplication app, string emulator, string typeName, CancellationToken ct)
    {
        var shown = await app.ResourceNotifications.WaitForResourceAsync(
            emulator, static update => update.Snapshot.Properties.Any(static property => property.Name is "emulator.version"), ct);
        var version = shown.Snapshot.Properties.Single(static property => property.Name is "emulator.version").Value?.ToString()?.Split(':')[0];
        var image = shown.Snapshot.Properties.Single(static property => property.Name is "container.image").Value?.ToString();

        await Assert.That(shown.Snapshot.ResourceTypeDisplayName).IsEqualTo(typeName);
        await Assert.That(version).IsNotNull().And.IsNotEmpty();
        await Assert.That(image).Contains(version!);
    }

    /// <summary>Real AWS and real Azure are HTTPS. A request that wants to leave the machine ends at a closed port.</summary>
    internal static IResourceBuilder<T> KeepAwayFromRealClouds<T>(IResourceBuilder<T> app) where T : IResourceWithEnvironment =>
        app.WithEnvironment("HTTPS_PROXY", "http://127.0.0.1:1").WithEnvironment("NO_PROXY", "127.0.0.1,localhost,.localhost.localstack.cloud,.dev.internal");

    private static async Task<string> QueueUrlAsync(DistributedApplication app, string stack, CancellationToken ct)
    {
        await app.ResourceNotifications.WaitForResourceAsync(stack, KnownResourceStates.Running, ct);
        return app.Services.GetRequiredService<DistributedApplicationModel>().Resources.OfType<ICloudFormationTemplateResource>()
            .Single(resource => string.Equals(resource.Name, stack, StringComparison.Ordinal))
            .Outputs!.Single(static output => output.OutputKey is "QueueUrl").OutputValue;
    }

    /// <summary>Reads with a client of the test, which trusts only this run's Floci.</summary>
    private static async Task<string[]> ReadBlobsAsync(FlociAzureResource floci, AzureStorageResource storage, int count, CancellationToken ct)
    {
        using var handler = FlociAzureCaTrust.CreateScopedTlsHandler(await FlociAzureCaTrust.FetchCaCertificatePemAsync(floci.PrimaryEndpoint.Port, ct));
        using var http = new HttpClient(handler);
        var container = new BlobServiceClient(
                new Uri(storage.Outputs["blobEndpoint"]!.ToString()!),
                new StorageSharedKeyCredential(storage.Outputs["name"]!.ToString(), Convert.ToBase64String("any key"u8)),
                new BlobClientOptions { Transport = new HttpClientTransport(http) })
            .GetBlobContainerClient("messages");

        List<string> names = [];
        await AzureDockerProcess.WaitUntilAsync(async token =>
        {
            names.Clear();
            await foreach (var blob in container.GetBlobsAsync(cancellationToken: token))
            {
                names.Add(blob.Name);
            }

            return names.Count >= count;
        }, TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(1), $"{count} blobs", ct);

        return await Task.WhenAll(names.Select(async name =>
        {
            var blob = await container.GetBlobClient(name).DownloadContentAsync(ct);
            return blob.Value.Content.ToString();
        }));
    }

    private static string Metadata(string key) => typeof(FlociAzureWithAwsTests).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>().Single(attribute => string.Equals(attribute.Key, key, StringComparison.Ordinal)).Value!;

    /// <summary>The AppHost of the sample before it is built, its app, and the blobs that the app writes.</summary>
    internal sealed record SqsToBlobSample(
        IDistributedApplicationTestingBuilder Builder, IResourceBuilder<DotnetProjectResource> Project, IResourceBuilder<AzureBlobStorageResource> Blobs);
}
