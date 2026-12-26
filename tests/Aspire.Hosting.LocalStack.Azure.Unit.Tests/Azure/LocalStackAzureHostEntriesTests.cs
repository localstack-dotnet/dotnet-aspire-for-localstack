using System.Net;
using System.Net.Sockets;
using System.Text;
using Aspire.Hosting.LocalStack.Azure.LocalStack;
using TUnit.Assertions.Enums;

namespace Aspire.Hosting.LocalStack.Azure.Unit.Tests.Azure;

public sealed class LocalStackAzureHostEntriesTests
{
    private const string Blob = "account.blob.core.azure.localhost.localstack.cloud";
    private const string Queue = "account.queue.core.azure.localhost.localstack.cloud";

    [Test]
    [Arguments($"https://{Blob}:43210/", new[] { Blob })]
    [Arguments($"BlobEndpoint=https://{Blob}:43210/;QueueEndpoint=https://{Queue}:43210/;AccountName=account", new[] { Blob, Queue })]
    [Arguments($$"""{ "blob": "https://{{Blob}}:43210/", "queue": "https://{{Queue}}:43210/" }""", new[] { Blob, Queue })]
    [Arguments("no address", new string[0])]
    public async Task A_Container_Gets_An_Entry_For_Each_Name_In_The_Outputs(string output, string[] names, CancellationToken cancellationToken)
    {
        var builder = AzureTestApplicationBuilder.CreateRunBuilder();
        var emulator = builder.AddLocalStackForAzure("azure");
        var storage = builder.AddAzureStorage("storage");
        var container = builder.AddContainer("app", "image").WithReference(storage.AddBlobs("blobs"));
        await using var app = builder.Build();
        await AzureTestApplicationBuilder.PublishBeforeStartAsync(app);
        storage.Resource.Outputs["address"] = output;
        storage.Resource.ProvisioningTaskCompletionSource = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        storage.Resource.ProvisioningTaskCompletionSource.SetResult();
        using var forwarder = new TcpListener(IPAddress.Loopback, 0);
        forwarder.Start();
        var endpoint = new EndpointReference(emulator.Resource, LocalStackAzureIdentityForwarder.EndpointName).EndpointAnnotation;
        endpoint.AllocatedEndpoint = new AllocatedEndpoint(endpoint, "127.0.0.1", ((IPEndPoint)forwarder.LocalEndpoint).Port);

        var arguments = await ReadArgumentsAsync(container.Resource, forwarder, cancellationToken);

        await Assert.That(arguments).IsEquivalentTo(names.SelectMany(static name => new object[] { "--add-host", $"{name}:10.0.0.9" }), CollectionOrdering.Matching);
    }

    private static async Task<List<object>> ReadArgumentsAsync(ContainerResource app, TcpListener forwarder, CancellationToken cancellationToken)
    {
        var answering = AnswerOnceAsync(forwarder, "10.0.0.9", cancellationToken);
        List<object> arguments = [];
        await app.Annotations.OfType<ContainerRuntimeArgsCallbackAnnotation>().Single().Callback(new ContainerRuntimeArgsCallbackContext(arguments, cancellationToken));
        forwarder.Stop();
        await answering.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        return arguments;
    }

    private static async Task AnswerOnceAsync(TcpListener listener, string body, CancellationToken cancellationToken)
    {
        using var client = await listener.AcceptTcpClientAsync(cancellationToken);
        await using var stream = client.GetStream();
        _ = await stream.ReadAsync(new byte[4096], cancellationToken);
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}"), cancellationToken);
    }
}
