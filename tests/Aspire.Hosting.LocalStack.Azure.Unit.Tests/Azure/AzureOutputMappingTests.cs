using System.Net;
using System.Text;
using System.Text.Json;
using Aspire.Hosting.LocalStack.Azure.Floci;

namespace Aspire.Hosting.LocalStack.Azure.Unit.Tests.Azure;

public sealed class AzureOutputMappingTests
{
    private const string DeploymentPath =
        "/subscriptions/00000000-0000-0000-0000-000000000001/resourceGroups/rg-test/providers/Microsoft.Resources/deployments/storage?api-version=2025-04-01";

    [Test]
    public async Task LocalArmHandler_Translates_Floci_Storage_Outputs_And_Keeps_NonAddress_Outputs_Typed()
    {
        const int hostPort = 41555;
        const string account = "flocistorage01";
        var armEndpoint = new Uri($"https://127.0.0.1:{hostPort}");

        var armResponseJson = $$"""
            {
              "id": "/subscriptions/00000000-0000-0000-0000-000000000001/resourceGroups/rg-test/providers/Microsoft.Resources/deployments/storage",
              "name": "storage",
              "properties": {
                "provisioningState": "Succeeded",
                "outputs": {
                  "id": { "type": "String", "value": "/subscriptions/00000000-0000-0000-0000-000000000001/resourceGroups/rg-test/providers/Microsoft.Storage/storageAccounts/{{account}}" },
                  "blobEndpoint": { "type": "String", "value": "https://{{account}}.blob.core.windows.net/" },
                  "name": { "type": "String", "value": "{{account}}" },
                  "queueEndpoint": { "type": "String", "value": "https://{{account}}.queue.core.windows.net/" },
                  "tableEndpoint": { "type": "String", "value": "https://{{account}}.table.core.windows.net/" },
                  "dataLakeEndpoint": { "type": "String", "value": "https://{{account}}.dfs.core.windows.net/" },
                  "replicaCount": { "type": "Int", "value": 3 },
                  "isHnsEnabled": { "type": "Bool", "value": false },
                  "settings": {
                    "type": "Object",
                    "value": { "values": ["https://{{account}}.blob.core.windows.net/", 3, false, "unchanged"] }
                  }
                }
              }
            }
            """;

        using var stub = new StubHttpHandler(_ => Json(armResponseJson));
        using var handler = new LocalArmDelegatingHandler(stub, armEndpoint, "Floci Azure", (address, name) => AzureEndpointTranslator.TranslateForFloci(address, name, hostPort), NoOtherService);
        using var client = new HttpClient(handler);

        using var response = await client.GetAsync(new Uri(armEndpoint, DeploymentPath));
        response.EnsureSuccessStatusCode();

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var outputs = doc.RootElement.GetProperty("properties").GetProperty("outputs");

        await Assert.That(outputs.GetProperty("blobEndpoint").GetProperty("value").GetString())
            .IsEqualTo($"https://127.0.0.1:{hostPort}/{account}");
        await Assert.That(outputs.GetProperty("queueEndpoint").GetProperty("value").GetString())
            .IsEqualTo($"https://127.0.0.1:{hostPort}/{account}-queue");
        await Assert.That(outputs.GetProperty("tableEndpoint").GetProperty("value").GetString())
            .IsEqualTo($"https://127.0.0.1:{hostPort}/{account}-table");
        await Assert.That(outputs.GetProperty("dataLakeEndpoint").GetProperty("value").GetString())
            .IsEqualTo($"https://127.0.0.1:{hostPort}/{account}");

        // Non-address outputs remain typed and untouched.
        await Assert.That(outputs.GetProperty("name").GetProperty("value").GetString()).IsEqualTo(account);
        await Assert.That(outputs.GetProperty("replicaCount").GetProperty("value").GetInt32()).IsEqualTo(3);
        await Assert.That(outputs.GetProperty("isHnsEnabled").GetProperty("value").GetBoolean()).IsFalse();

        var nestedValues = outputs.GetProperty("settings").GetProperty("value").GetProperty("values");
        await Assert.That(nestedValues.GetRawText()).IsEqualTo($"""["https://127.0.0.1:{hostPort}/{account}",3,false,"unchanged"]""");
    }

    [Test]
    public async Task LocalArmHandler_Validates_LocalStack_Storage_Outputs_And_Rejects_Mismatched_Port()
    {
        const int expectedPort = 44888;
        const string account = "lsstorage01";
        var armEndpoint = new Uri($"https://azure.localhost.localstack.cloud:{expectedPort}");

        static string BuildDeploymentJson(int advertisedPort) => $$"""
            {
              "properties": {
                "provisioningState": "Succeeded",
                "outputs": {
                  "name": { "type": "String", "value": "{{account}}" },
                  "blobEndpoint": { "type": "String", "value": "https://{{account}}.blob.core.azure.localhost.localstack.cloud:{{advertisedPort}}/" }
                }
              }
            }
            """;

        // Matching port succeeds and preserves logical authority.
        using (var validStub = new StubHttpHandler(_ => Json(BuildDeploymentJson(expectedPort))))
        using (var validHandler = new LocalArmDelegatingHandler(validStub, armEndpoint, "LocalStack Azure", (address, name) => AzureEndpointTranslator.TranslateForLocalStack(address, name, expectedPort), NoOtherService))
        using (var client = new HttpClient(validHandler))
        {
            using var response = await client.GetAsync(new Uri(armEndpoint, DeploymentPath));
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var blobEndpoint = doc.RootElement.GetProperty("properties").GetProperty("outputs")
                .GetProperty("blobEndpoint").GetProperty("value").GetString();
            await Assert.That(blobEndpoint).IsEqualTo($"https://{account}.blob.core.azure.localhost.localstack.cloud:{expectedPort}/");
        }

        // Mismatched port (e.g. hardcoded :4566 when allocated port is 44888) is rejected.
        using var wrongPortStub = new StubHttpHandler(_ => Json(BuildDeploymentJson(4566)));
        using var wrongPortHandler = new LocalArmDelegatingHandler(wrongPortStub, armEndpoint, "LocalStack Azure", (address, name) => AzureEndpointTranslator.TranslateForLocalStack(address, name, expectedPort), NoOtherService);
        using var wrongPortClient = new HttpClient(wrongPortHandler);

        var ex = await Assert.ThrowsAsync<AzureDeploymentRejectedException>(() =>
            wrongPortClient.GetAsync(new Uri(armEndpoint, DeploymentPath)));
        await Assert.That(ex!.Message).Contains("4566").And.Contains("44888");
    }

    [Test]
    [Arguments("not-a-valid-uri", "invalid ARM output URI")]
    [Arguments("https://evil.example.com/", "unrecognized or public Azure host")]
    [Arguments("https://flocistorage01.blob.core.windows.net.evil.com/", "unrecognized or public Azure host")]
    [Arguments("https://wrongacct.blob.core.windows.net/", "instead of expected")]
    [Arguments("https://flocistorage01.blob.core.windows.net/unexpected-path", "unexpected path")]
    [Arguments("https://user:secret@flocistorage01.blob.core.windows.net/", "userinfo, query, or fragment")]
    public async Task LocalArmHandler_Rejects_Invalid_Output_Unrecognized_Public_Host_And_Lookalikes(
        string badBlobEndpoint,
        string expectedReasonFragment)
    {
        const int hostPort = 41555;
        var armEndpoint = new Uri($"https://127.0.0.1:{hostPort}");
        var json = $$"""
            {
              "properties": {
                "provisioningState": "Succeeded",
                "outputs": {
                  "name": { "type": "String", "value": "flocistorage01" },
                  "blobEndpoint": { "type": "String", "value": "{{badBlobEndpoint}}" }
                }
              }
            }
            """;

        using var stub = new StubHttpHandler(_ => Json(json));
        using var handler = new LocalArmDelegatingHandler(stub, armEndpoint, "Floci Azure", (address, name) => AzureEndpointTranslator.TranslateForFloci(address, name, hostPort), NoOtherService);
        using var client = new HttpClient(handler);

        var ex = await Assert.ThrowsAsync<AzureDeploymentRejectedException>(() =>
            client.GetAsync(new Uri(armEndpoint, DeploymentPath)));
        await Assert.That(ex!.Message).Contains(expectedReasonFragment);
    }

    [Test]
    [Arguments("""{ "url": "https://public.invalid/" }""", "unrecognized public or non-local host 'public.invalid' on ARM output 'url'")]
    [Arguments("""["harmless", "https://public.invalid/"]""", "unrecognized public or non-local host 'public.invalid' on ARM output 'settings'")]
    [Arguments("\"myserver.database.windows.net\"", "invalid ARM output URI for 'settings'")]
    [Arguments("\"DefaultEndpointsProtocol=https;AccountName=account;AccountKey=a2V5\"", "ARM output 'settings' because it names a storage account without an endpoint. A client would go to public Azure. Put the endpoint of every storage service that the app uses into the output, for example BlobEndpoint and QueueEndpoint, and add an output 'name' with the name of the account")]
    [Arguments("\"AccountName = account;AccountKey=a2V5\"", "ARM output 'settings' because it names a storage account without an endpoint. A client would go to public Azure. Put the endpoint of every storage service that the app uses into the output, for example BlobEndpoint and QueueEndpoint, and add an output 'name' with the name of the account")]
    public async Task LocalArmHandler_Rejects_Public_Addresses_In_Any_Output(string value, string expectedReason)
    {
        var armEndpoint = new Uri("https://127.0.0.1:41555");
        var json = $$"""
            {
              "properties": {
                "provisioningState": "Succeeded",
                "outputs": {
                  "settings": { "value": {{value}} }
                }
              }
            }
            """;
        using var stub = new StubHttpHandler(_ => Json(json));
        using var handler = new LocalArmDelegatingHandler(
            stub, armEndpoint, "Floci Azure", (_, _) => throw new InvalidOperationException("Not a Storage endpoint"), NoOtherService);
        using var client = new HttpClient(handler);

        var failure = await Assert.ThrowsAsync<AzureDeploymentRejectedException>(async () =>
        {
            using var response = await client.GetAsync(new Uri(armEndpoint, DeploymentPath));
        });

        await Assert.That(failure!.Message).IsEqualTo($"Floci Azure rejected {expectedReason}.");
    }

    [Test]
    [Arguments("https://azure.localhost.localstack.cloud:41555", "https://kv-1.vault.azure.localhost.localstack.cloud:41555/", "https://kv-1.vault.azure.localhost.localstack.cloud:41555/")]
    [Arguments("https://azure.localhost.localstack.cloud:41555", "https://kv-1.vault.azure.localhost.localstack.cloud:41555/secrets/greeting", "https://kv-1.vault.azure.localhost.localstack.cloud:41555/secrets/greeting")]
    [Arguments("https://127.0.0.1:41555", "https://res-1.search.windows.net", "https://127.0.0.1:41555/res-1-search")]
    [Arguments("https://127.0.0.1:41555", "Endpoint=https://res-1.search.windows.net;Key=a=b", "Endpoint=https://127.0.0.1:41555/res-1-search;Key=a=b")]
    public async Task An_Address_Of_Another_Service_Passes_When_It_Ends_At_The_Emulator(string emulator, string advertised, string expected)
    {
        var published = await DeployAsync(emulator, advertised);
        await Assert.That(published).IsEqualTo(expected);
    }

    [Test]
    [Arguments("https://azure.localhost.localstack.cloud:41555", "https://kv-1.vault.azure.localhost.localstack.cloud:4510/", "kv-1.vault.azure.localhost.localstack.cloud")]
    [Arguments("https://azure.localhost.localstack.cloud:41555", "http://kv-1.vault.azure.localhost.localstack.cloud:41555/", "kv-1.vault.azure.localhost.localstack.cloud")]
    [Arguments("https://azure.localhost.localstack.cloud:41555", "https://kv-1.vault.azure.localhost.localstack.cloud.example.com:41555/", "kv-1.vault.azure.localhost.localstack.cloud.example.com")]
    [Arguments("https://azure.localhost.localstack.cloud:41555", "https://notazure.localhost.localstack.cloud:41555/", "notazure.localhost.localstack.cloud")]
    [Arguments("https://azure.localhost.localstack.cloud:41555", "https://res-1.search.windows.net/", "res-1.search.windows.net")]
    [Arguments("https://127.0.0.1:41555", "https://somebody-else.search.windows.net", "somebody-else.search.windows.net")]
    [Arguments("https://127.0.0.1:41555", "https://res-1.vault.azure.net/", "res-1.vault.azure.net")]
    [Arguments("https://127.0.0.1:41555", "Endpoint=https://res-1.search.windows.net;Other=https://public.invalid/", "public.invalid")]
    [Arguments("https://azure.localhost.localstack.cloud:41555", "https://kv-1.vault.azure.localhost.localstack.cloud:41555/;Other=https://public.invalid/", "public.invalid")]
    public async Task An_Address_That_Can_End_Elsewhere_Stops_The_Deployment(string emulator, string advertised, string refusedHost)
    {
        var failure = await Assert.ThrowsAsync<AzureDeploymentRejectedException>(() => DeployAsync(emulator, advertised));

        await Assert.That(failure!.Message).IsEqualTo($"Emulator rejected unrecognized public or non-local host '{refusedHost}' on ARM output 'address'.");
    }

    [Test]
    [Arguments("https://azure.localhost.localstack.cloud:41555", "https://kv-1.vault.azure.localhost.localstack.cloud:41555/,https://public.invalid/")]
    [Arguments("https://azure.localhost.localstack.cloud:41555", "https://kv-1.vault.azure.localhost.localstack.cloud:41555/ Other=https://public.invalid/")]
    [Arguments("https://azure.localhost.localstack.cloud:41555", "https://kv-1.vault.azure.localhost.localstack.cloud:41555/,my.database.windows.net")]
    [Arguments("https://127.0.0.1:41555", "Endpoint=https://res-1.search.windows.net/,https://public.invalid/")]
    public async Task A_Second_Address_Behind_A_Good_One_Stops_The_Deployment(string emulator, string advertised)
    {
        var failure = await Assert.ThrowsAsync<AzureDeploymentRejectedException>(() => DeployAsync(emulator, advertised));

        await Assert.That(failure!.Message).IsEqualTo("Emulator rejected ARM output 'address' because another address follows the first one.");
    }

    [Test]
    [Arguments("http://127.0.0.1:41555/downgrade", "scheme downgrade")]
    [Arguments("https://management.azure.com/redirect", "different authority")]
    [Arguments("https://127.0.0.1:41555/same?token=leaked", "userinfo, query, or fragment")]
    public async Task LocalArmHandler_Rejects_Unsafe_Redirects_And_Blocks_NonLocal_Outbound_Requests(
        string redirectLocation,
        string expectedReasonFragment)
    {
        const int hostPort = 41555;
        var armEndpoint = new Uri($"https://127.0.0.1:{hostPort}");
        var innerCalls = 0;

        using var stub = new StubHttpHandler(_ =>
        {
            Interlocked.Increment(ref innerCalls);
            var response = new HttpResponseMessage(HttpStatusCode.Found);
            response.Headers.Location = new Uri(redirectLocation);
            return response;
        });
        using var handler = new LocalArmDelegatingHandler(stub, armEndpoint, "Floci Azure", (address, name) => AzureEndpointTranslator.TranslateForFloci(address, name, hostPort), NoOtherService);
        using var client = new HttpClient(handler);

        // Unsafe redirect from ARM fails immediately.
        var redirectEx = await Assert.ThrowsAsync<AzureDeploymentRejectedException>(() =>
            client.GetAsync(new Uri(armEndpoint, DeploymentPath)));
        await Assert.That(redirectEx!.Message).Contains(expectedReasonFragment);

        // Outbound request to public ARM is blocked before reaching the inner transport.
        var callsBefore = Volatile.Read(ref innerCalls);
        await Assert.ThrowsAsync<AzureDeploymentRejectedException>(() =>
            client.GetAsync(new Uri("https://management.azure.com/subscriptions?api-version=2022-12-01")));
        await Assert.That(Volatile.Read(ref innerCalls)).IsEqualTo(callsBefore);
    }

    [Test]
    public async Task FlociContainerEndpointValueProvider_Rewrites_Host_View_To_Container_View_And_Preserves_References()
    {
        var builder = AzureTestApplicationBuilder.CreateRunBuilder();
        var floci = builder.AddFlociForAzure("floci-az");
        var storage = builder.AddAzureStorage("storage");
        var blobs = storage.AddBlobs("blobs");
        var container = builder.AddContainer("worker", "unused-image").WithReference(blobs);

        await using var app = builder.Build();
        await AzureTestApplicationBuilder.PublishBeforeStartAsync(app);

        var endpointAnnotation = floci.Resource.Annotations.OfType<EndpointAnnotation>()
            .Single(static e => string.Equals(e.Name, FlociAzureResource.PrimaryEndpointName, StringComparison.Ordinal));
        endpointAnnotation.AllocatedEndpoint = new AllocatedEndpoint(endpointAnnotation, "127.0.0.1", 43210);

        storage.Resource.Outputs["blobEndpoint"] = "https://127.0.0.1:43210/flociacct01";
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        tcs.TrySetResult();
        storage.Resource.ProvisioningTaskCompletionSource = tcs;

        var context = new EnvironmentCallbackContext(builder.ExecutionContext, container.Resource);
        foreach (var callback in container.Resource.Annotations.OfType<EnvironmentCallbackAnnotation>())
        {
            await callback.Callback(context);
        }

        var connStringProvider = context.EnvironmentVariables["ConnectionStrings__blobs"] as IValueProvider;
        await Assert.That(connStringProvider).IsTypeOf<FlociContainerEndpointValueProvider>();

        var resolved = await connStringProvider!.GetValueAsync();
        await Assert.That(resolved).IsEqualTo($"https://floci-az.dev.internal:{FlociAzureContainerImageTags.DefaultContainerPort}/flociacct01");

        // Underlying references must remain intact so DCP tracks storage provisioning dependency.
        var references = ((IValueWithReferences)connStringProvider).References.ToArray();
        await Assert.That(references).IsNotEmpty();
    }

    private static Uri? NoOtherService(Uri advertised, string? name) => null;

    /// <summary>Gives the output <c>address</c> of a deployed resource named <c>res-1</c> as Aspire gets it.</summary>
    private static async Task<string?> DeployAsync(string emulator, string advertised)
    {
        var endpoint = new Uri(emulator);
        using var stub = new StubHttpHandler(_ => Json(
            $$"""{ "properties": { "provisioningState": "Succeeded", "outputs": { "name": { "value": "res-1" }, "address": { "value": "{{advertised}}" } } } }"""));
        using var handler = new LocalArmDelegatingHandler(stub, endpoint, "Emulator", (_, _) => throw new InvalidOperationException("Not a Storage endpoint"),
            endpoint.Host is "127.0.0.1" ? (address, name) => AzureEndpointTranslator.TranslateFlociService(address, name, endpoint.Port) : NoOtherService);
        using var client = new HttpClient(handler);
        using var response = await client.GetAsync(new Uri(endpoint, DeploymentPath));
        using var answer = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return answer.RootElement.GetProperty("properties").GetProperty("outputs").GetProperty("address").GetProperty("value").GetString();
    }

    private static HttpResponseMessage Json(string content) =>
        new(HttpStatusCode.OK) { Content = new StringContent(content, Encoding.UTF8, "application/json") };

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}
