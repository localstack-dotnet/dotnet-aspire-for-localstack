using System.Net;
using System.Text;
using System.Text.Json;
using Aspire.Hosting.LocalStack.Azure.Floci;

namespace Aspire.Hosting.LocalStack.Azure.Unit.Tests.Azure;

public class AzureOutputMappingTests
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
                  "name": { "type": "String", "value": "{{account}}" },
                  "id": { "type": "String", "value": "/subscriptions/00000000-0000-0000-0000-000000000001/resourceGroups/rg-test/providers/Microsoft.Storage/storageAccounts/{{account}}" },
                  "blobEndpoint": { "type": "String", "value": "https://{{account}}.blob.core.windows.net/" },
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

        using var stub = new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(armResponseJson, Encoding.UTF8, "application/json"),
        });
        using var handler = new LocalArmDelegatingHandler(
            stub,
            armEndpoint,
            "Floci Azure",
            (advertised, expectedAccount) => AzureEndpointTranslator.TranslateForFloci(
                advertised,
                expectedAccount,
                "floci-az",
                hostPort,
                FlociAzureContainerImageTags.DefaultContainerPort,
                AzureEndpointView.Host,
                useHttps: true));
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

        // Non-address outputs remain typed and untouched (AZ-9).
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
        using (var validStub = new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(BuildDeploymentJson(expectedPort), Encoding.UTF8, "application/json"),
        }))
        using (var validHandler = new LocalArmDelegatingHandler(
            validStub,
            armEndpoint,
            "LocalStack Azure",
            (advertised, expectedAccount) => AzureEndpointTranslator.TranslateForLocalStack(
                advertised, expectedAccount, "localstack-azure", expectedPort, AzureEndpointView.Host)))
        using (var client = new HttpClient(validHandler))
        {
            using var response = await client.GetAsync(new Uri(armEndpoint, DeploymentPath));
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var blobEndpoint = doc.RootElement.GetProperty("properties").GetProperty("outputs")
                .GetProperty("blobEndpoint").GetProperty("value").GetString();
            await Assert.That(blobEndpoint).IsEqualTo($"https://{account}.blob.core.azure.localhost.localstack.cloud:{expectedPort}/");
        }

        // Mismatched port (e.g. hardcoded :4566 when allocated port is 44888) is rejected.
        using var wrongPortStub = new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(BuildDeploymentJson(4566), Encoding.UTF8, "application/json"),
        });
        using var wrongPortHandler = new LocalArmDelegatingHandler(
            wrongPortStub,
            armEndpoint,
            "LocalStack Azure",
            (advertised, expectedAccount) => AzureEndpointTranslator.TranslateForLocalStack(
                advertised, expectedAccount, "localstack-azure", expectedPort, AzureEndpointView.Host));
        using var wrongPortClient = new HttpClient(wrongPortHandler);

        var ex = await Assert.ThrowsAsync<AzureOutputValidationException>(() =>
            wrongPortClient.GetAsync(new Uri(armEndpoint, DeploymentPath)));
        await Assert.That(ex!.SanitizedReason).Contains("4566").And.Contains("44888");
    }

    [Test]
    [Arguments("not-a-valid-uri", "invalid ARM output URI")]
    [Arguments("https://evil.example.com/", "unrecognized or public Azure host")]
    [Arguments("https://flocistorage01.blob.core.windows.net.evil.com/", "unrecognized or public Azure host")]
    [Arguments("https://wrongacct.blob.core.windows.net/", "instead of expected")]
    [Arguments("https://flocistorage01.blob.core.windows.net/unexpected-path", "unexpected path")]
    [Arguments("https://user:secret@flocistorage01.blob.core.windows.net/", "userinfo, query, or fragment")]
    public async Task LocalArmHandler_Rejects_Invalid_Output_Unrecognized_Public_Host_And_Lookalikes_AZ9(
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

        using var stub = new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        });
        using var handler = new LocalArmDelegatingHandler(
            stub,
            armEndpoint,
            "Floci Azure",
            (advertised, expectedAccount) => AzureEndpointTranslator.TranslateForFloci(
                advertised, expectedAccount, "floci-az", hostPort, FlociAzureContainerImageTags.DefaultContainerPort, AzureEndpointView.Host));
        using var client = new HttpClient(handler);

        var ex = await Assert.ThrowsAsync<AzureOutputValidationException>(() =>
            client.GetAsync(new Uri(armEndpoint, DeploymentPath)));
        await Assert.That(ex!.SanitizedReason).Contains(expectedReasonFragment);
    }

    [Test]
    [Arguments("""{ "url": "https://public.invalid/" }""", "url")]
    [Arguments("""["https://public.invalid/"]""", "settings")]
    public async Task LocalArmHandler_Rejects_Public_URIs_In_Objects_And_Arrays_AZ9(string value, string outputKey)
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
        using var stub = new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        });
        using var handler = new LocalArmDelegatingHandler(
            stub, armEndpoint, "Floci Azure", (_, _) => throw new InvalidOperationException("Not a Storage endpoint"));
        using var client = new HttpClient(handler);

        var failure = await Assert.ThrowsAsync<AzureOutputValidationException>(async () =>
        {
            using var response = await client.GetAsync(new Uri(armEndpoint, DeploymentPath));
        });

        await Assert.That(failure!.SanitizedReason).IsEqualTo(
            $"Floci Azure rejected unrecognized public or non-local host 'public.invalid' on ARM output '{outputKey}'.");
    }

    [Test]
    [Arguments("http://127.0.0.1:41555/downgrade", "scheme downgrade")]
    [Arguments("https://management.azure.com/redirect", "different authority")]
    [Arguments("https://127.0.0.1:41555/same?token=leaked", "userinfo, query, or fragment")]
    public async Task LocalArmHandler_Rejects_Unsafe_Redirects_And_Blocks_NonLocal_Outbound_Requests_AZ9(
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
        using var handler = new LocalArmDelegatingHandler(
            stub,
            armEndpoint,
            "Floci Azure",
            (advertised, expectedAccount) => AzureEndpointTranslator.TranslateForFloci(
                advertised, expectedAccount, "floci-az", hostPort, FlociAzureContainerImageTags.DefaultContainerPort, AzureEndpointView.Host));
        using var client = new HttpClient(handler);

        // Unsafe redirect from ARM fails immediately.
        var redirectEx = await Assert.ThrowsAsync<AzureOutputValidationException>(() =>
            client.GetAsync(new Uri(armEndpoint, DeploymentPath)));
        await Assert.That(redirectEx!.SanitizedReason).Contains(expectedReasonFragment);

        // Outbound request to public ARM is blocked before reaching the inner transport.
        var callsBefore = Volatile.Read(ref innerCalls);
        await Assert.ThrowsAsync<AzureOutputValidationException>(() =>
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
        await Assert.That(resolved).IsEqualTo($"https://floci-az:{FlociAzureContainerImageTags.DefaultContainerPort}/flociacct01");

        // Underlying references must remain intact so DCP tracks storage provisioning dependency.
        var references = ((IValueWithReferences)connStringProvider).References.ToArray();
        await Assert.That(references).IsNotEmpty();
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}
