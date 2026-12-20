namespace Aspire.Hosting.LocalStack.Azure.Unit.Tests.Azure;

/// <summary>
/// Verifies that <c>AddFlociForAzure</c> wires workload Managed Identity, caller-scoped CA trust,
/// ambient credential masking, and the read-only sentinel directly from <c>AzureBridge</c>.
/// </summary>
public class AzureWorkloadAutoWireTests
{
    [Test]
    public async Task AddFlociForAzure_Wires_Host_And_Container_Workloads_Referencing_Adopted_Blobs_And_Preserves_Azurite_And_Unrelated()
    {
        var builder = AzureTestApplicationBuilder.CreateRunBuilder();
        var floci = builder.AddFlociForAzure("floci-az");
        var adoptedStorage = builder.AddAzureStorage("adopted-storage");
        var adoptedBlobs = adoptedStorage.AddBlobs("adopted-blobs");
        var azuriteStorage = builder.AddAzureStorage("azurite-storage").RunAsEmulator();
        var azuriteBlobs = azuriteStorage.AddBlobs("azurite-blobs");

        var hostWorker = builder.AddExecutable("host-worker", "dotnet", ".")
            .WithEnvironment("AZURE_CLIENT_SECRET", "competing-host-secret")
            .WithEnvironment("AWS_ENDPOINT_URL", "http://127.0.0.1:4566")
            .WithReference(adoptedBlobs);
        var containerWorker = builder.AddContainer("container-worker", "mcr.microsoft.com/dotnet/aspnet:10.0")
            .WithEnvironment("AZURE_CLIENT_ID", "competing-container-client")
            .WithEnvironment("AWS_REGION", "eu-central-1")
            .WithReference(adoptedBlobs);
        var azuriteOnlyWorker = builder.AddContainer("azurite-worker", "mcr.microsoft.com/dotnet/aspnet:10.0")
            .WithReference(azuriteBlobs);
        var unrelatedContainer = builder.AddContainer("redis", "redis:7");

        await using var app = builder.Build();
        await AzureTestApplicationBuilder.PublishBeforeStartAsync(app);
        // Repeat pass must be idempotent.
        await AzureTestApplicationBuilder.PublishBeforeStartAsync(app);

        try
        {
            // Host worker wired by AzureBridge (NOT manually in test).
            await Assert.That(hostWorker.Resource.Annotations.OfType<WaitAnnotation>().Select(static w => w.Resource.Name))
                .Contains("floci-az");
            var hostEnv = await EvaluateEnvironmentAsync(builder.ExecutionContext, hostWorker.Resource);
            await Assert.That(hostEnv[WorkloadIdentity.TokenCredentialsKey]).IsEqualTo("ManagedIdentityCredential");
            await Assert.That(hostEnv[WorkloadIdentity.IdentityHeaderKey]).IsEqualTo(floci.Resource.ManagedIdentityHeaderSecret);
            await Assert.That(hostEnv[WorkloadIdentity.SslCertFileKey]).IsEqualTo(floci.Resource.HostScopedCaBundlePath);
            await Assert.That(hostEnv[WorkloadIdentity.IdentityEndpointKey]).IsTypeOf<ReferenceExpression>();
            var hostExpr = (ReferenceExpression)hostEnv[WorkloadIdentity.IdentityEndpointKey];
            await Assert.That(hostExpr.Format).IsEqualTo("https://127.0.0.1:{0}/msi/token");
            await Assert.That(hostEnv["AZURE_CLIENT_SECRET"]).IsEqualTo(string.Empty);
            await Assert.That(hostEnv["AWS_ENDPOINT_URL"]).IsEqualTo("http://127.0.0.1:4566");

            // Container worker wired with container-network MSI expression + read-only CA bind mount.
            await Assert.That(containerWorker.Resource.Annotations.OfType<WaitAnnotation>().Select(static w => w.Resource.Name))
                .Contains("floci-az");
            var caMounts = containerWorker.Resource.Annotations.OfType<ContainerMountAnnotation>()
                .Where(static mount => string.Equals(mount.Target, FlociAzureResource.ContainerScopedCaMountPath, StringComparison.Ordinal))
                .ToArray();
            await Assert.That(caMounts).HasSingleItem();
            await Assert.That(caMounts[0].IsReadOnly).IsTrue();
            await Assert.That(caMounts[0].Source).IsEqualTo(floci.Resource.ScopedCaBundleDirectory);

            var containerEnv = await EvaluateEnvironmentAsync(builder.ExecutionContext, containerWorker.Resource);
            await Assert.That(containerEnv[WorkloadIdentity.TokenCredentialsKey]).IsEqualTo("ManagedIdentityCredential");
            await Assert.That(containerEnv[WorkloadIdentity.IdentityHeaderKey]).IsEqualTo(floci.Resource.ManagedIdentityHeaderSecret);
            await Assert.That(containerEnv[WorkloadIdentity.SslCertFileKey]).IsEqualTo(FlociAzureResource.ContainerScopedCaBundlePath);
            var containerExpr = (ReferenceExpression)containerEnv[WorkloadIdentity.IdentityEndpointKey];
            await Assert.That(containerExpr.Format).IsEqualTo("https://floci-az:{0}/msi/token");
            await Assert.That(containerEnv.ContainsKey("AZURE_CLIENT_ID")).IsFalse();
            await Assert.That(containerEnv["AWS_REGION"]).IsEqualTo("eu-central-1");

            // Azurite-only and unrelated containers do NOT get Floci Managed Identity or waits on Floci.
            await Assert.That(azuriteOnlyWorker.Resource.Annotations.OfType<WaitAnnotation>().Select(static w => w.Resource.Name))
                .DoesNotContain("floci-az");
            await Assert.That(unrelatedContainer.Resource.Annotations.OfType<WaitAnnotation>()).IsEmpty();
            var unrelatedEnv = await EvaluateEnvironmentAsync(builder.ExecutionContext, unrelatedContainer.Resource);
            await Assert.That(unrelatedEnv.ContainsKey(WorkloadIdentity.TokenCredentialsKey)).IsFalse();
            await Assert.That(unrelatedEnv.ContainsKey(WorkloadIdentity.IdentityEndpointKey)).IsFalse();
        }
        finally
        {
            floci.Resource.CleanupScopedCaBundleDirectory();
        }
    }

    [Test]
    public async Task AzureBridge_Attached_Sentinel_Rejects_EnvironmentCredential_On_Unwired_Workload()
    {
        var builder = AzureTestApplicationBuilder.CreateRunBuilder();
        builder.AddFlociForAzure("floci-az");
        var worker = builder.AddExecutable("plain-worker", "dotnet", ".")
            .WithEnvironment("AZURE_TOKEN_CREDENTIALS", "EnvironmentCredential");

        await using var app = builder.Build();
        await AzureTestApplicationBuilder.PublishBeforeStartAsync(app);

        var error = await Assert.ThrowsAsync<DistributedApplicationException>(
            () => EvaluateEnvironmentAsync(builder.ExecutionContext, worker.Resource));
        await Assert.That(error!.Message).Contains("plain-worker").And.Contains("AZURE_TOKEN_CREDENTIALS");
    }

    private static async Task<Dictionary<string, object>> EvaluateEnvironmentAsync(
        DistributedApplicationExecutionContext executionContext,
        IResource resource)
    {
        var context = new EnvironmentCallbackContext(executionContext, resource);
        foreach (var callback in resource.Annotations.OfType<EnvironmentCallbackAnnotation>())
        {
            await callback.Callback(context);
        }

        return context.EnvironmentVariables;
    }
}
