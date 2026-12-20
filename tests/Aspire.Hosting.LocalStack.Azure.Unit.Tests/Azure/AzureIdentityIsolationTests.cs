namespace Aspire.Hosting.LocalStack.Azure.Unit.Tests.Azure;

public class AzureIdentityIsolationTests
{
    [Test]
    public async Task Floci_Host_Workload_Masks_Ambient_Azure_Credentials_And_Preserves_Aws_Settings()
    {
        var builder = AzureTestApplicationBuilder.CreateRunBuilder();
        var floci = builder.AddFlociForAzure("floci-az");
        var env = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["AZURE_CLIENT_ID"] = "competing-client",
            ["AZURE_CLIENT_SECRET"] = "competing-secret",
            ["AZURE_TENANT_ID"] = "competing-tenant",
            ["AZURE_AUTHORITY_HOST"] = "https://login.microsoftonline.com/",
            ["AWS_ENDPOINT_URL"] = "http://127.0.0.1:4566",
            ["AWS_REGION"] = "eu-central-1",
            ["LocalStack__Session__RegionName"] = "eu-central-1",
        };

        WorkloadIdentity.ApplyFlociManagedIdentity(
            env,
            floci.Resource,
            AzureEndpointView.Host,
            allocatedHostPort: 43210,
            containerPort: 10000,
            scopedCaBundlePath: "/tmp/test-ca-bundle.pem");

        await Assert.That(env["AZURE_TOKEN_CREDENTIALS"]).IsEqualTo("ManagedIdentityCredential");
        await Assert.That(env["IDENTITY_ENDPOINT"]).IsEqualTo("https://127.0.0.1:43210/msi/token");
        await Assert.That(env["IDENTITY_HEADER"]).IsEqualTo(floci.Resource.ManagedIdentityHeaderSecret);
        await Assert.That(floci.Resource.ManagedIdentityHeaderSecret).DoesNotContain("floci-az");
        await Assert.That(env["SSL_CERT_FILE"]).IsEqualTo("/tmp/test-ca-bundle.pem");

        // Ambient Azure identity keys are masked with empty strings on host processes.
        foreach (var key in WorkloadIdentity.AmbientAzureCredentialKeys)
        {
            await Assert.That(env[key]).IsEqualTo(string.Empty);
        }

        // AWS settings remain completely untouched.
        await Assert.That(env["AWS_ENDPOINT_URL"]).IsEqualTo("http://127.0.0.1:4566");
        await Assert.That(env["AWS_REGION"]).IsEqualTo("eu-central-1");
        await Assert.That(env["LocalStack__Session__RegionName"]).IsEqualTo("eu-central-1");

        // Resulting host environment passes the read-only sentinel.
        await Assert.That(() => AzureIdentitySentinel.InspectEnvironment("host-worker", env, isContainer: false)).ThrowsNothing();
    }

    [Test]
    public async Task Floci_Container_Workload_Removes_Competing_Azure_Keys_And_Targets_Container_Service()
    {
        var builder = AzureTestApplicationBuilder.CreateRunBuilder();
        var floci = builder.AddFlociForAzure("floci-az");
        var env = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["AZURE_CLIENT_ID"] = "competing-client",
            ["AZURE_TENANT_ID"] = "competing-tenant",
            ["AWS_ENDPOINT_URL"] = "http://localstack:4566",
        };

        WorkloadIdentity.ApplyFlociManagedIdentity(
            env,
            floci.Resource,
            AzureEndpointView.Container,
            allocatedHostPort: 43210,
            containerPort: 10000,
            scopedCaBundlePath: "/etc/ssl/floci-ca.pem");

        await Assert.That(env["AZURE_TOKEN_CREDENTIALS"]).IsEqualTo("ManagedIdentityCredential");
        await Assert.That(env["IDENTITY_ENDPOINT"]).IsEqualTo("https://floci-az:10000/msi/token");
        await Assert.That(env["IDENTITY_HEADER"]).IsEqualTo(floci.Resource.ManagedIdentityHeaderSecret);
        await Assert.That(env["SSL_CERT_FILE"]).IsEqualTo("/etc/ssl/floci-ca.pem");

        foreach (var key in WorkloadIdentity.AmbientAzureCredentialKeys)
        {
            await Assert.That(env.ContainsKey(key)).IsFalse();
        }

        await Assert.That(env["AWS_ENDPOINT_URL"]).IsEqualTo("http://localstack:4566");
        await Assert.That(() => AzureIdentitySentinel.InspectEnvironment("container-worker", env, isContainer: true)).ThrowsNothing();
    }

    [Test]
    [Arguments("AZURE_AUTHORITY_HOST", "https://login.microsoftonline.com/")]
    [Arguments("IDENTITY_ENDPOINT", "https://management.azure.com/msi/token")]
    [Arguments("ConnectionStrings__blobs", "https://realacct.blob.core.windows.net/")]
    [Arguments("ConnectionStrings__blobs", "DefaultEndpointsProtocol=https;AccountName=realacct;BlobEndpoint=https://realacct.blob.core.windows.net/")]
    [Arguments("Aspire__Azure__Storage__Blobs__blobs__ServiceUri", "https://realacct.blob.core.windows.net/")]
    public async Task Sentinel_Rejects_Public_Azure_Endpoints_Without_Leaking_Values(string key, string value)
    {
        var env = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            [key] = value,
        };

        var error = await Assert.ThrowsAsync<DistributedApplicationException>(() =>
        {
            AzureIdentitySentinel.InspectEnvironment("worker", env, isContainer: false);
            return Task.CompletedTask;
        });

        await Assert.That(error!.Message).Contains("worker").And.Contains(key);
        await Assert.That(error.Message).DoesNotContain(value);
    }

    [Test]
    [Arguments("EnvironmentCredential", false)]
    [Arguments("EnvironmentCredential", true)]
    [Arguments("prod", false)]
    [Arguments("prod", true)]
    [Arguments("AzureCliCredential", false)]
    [Arguments("InteractiveBrowserCredential", false)]
    [Arguments("VisualStudioCredential", false)]
    [Arguments("dev", false)]
    public async Task Sentinel_Rejects_Developer_And_EnvironmentCredential_Selection(string selector, bool isContainer)
    {
        var env = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["AZURE_TOKEN_CREDENTIALS"] = selector,
        };

        var error = await Assert.ThrowsAsync<DistributedApplicationException>(() =>
        {
            AzureIdentitySentinel.InspectEnvironment("worker", env, isContainer);
            return Task.CompletedTask;
        });

        await Assert.That(error!.Message).Contains("worker").And.Contains("AZURE_TOKEN_CREDENTIALS");
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Sentinel_Rejects_Foreign_Azure_Client_Secret_On_Host_And_Container_Without_Leaking_Secret(bool isContainer)
    {
        var env = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["AZURE_CLIENT_SECRET"] = "super-secret-sentinel-probe",
        };

        var error = await Assert.ThrowsAsync<DistributedApplicationException>(() =>
        {
            AzureIdentitySentinel.InspectEnvironment("workload", env, isContainer);
            return Task.CompletedTask;
        });

        await Assert.That(error!.Message).Contains("workload").And.Contains("AZURE_CLIENT_SECRET");
        await Assert.That(error.Message).DoesNotContain("super-secret-sentinel-probe");
    }

    [Test]
    public async Task Sentinel_Allows_Azurite_And_Aws_Settings_Alongside_Emulated_Azure()
    {
        var env = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["ConnectionStrings__azurite"] = "DefaultEndpointsProtocol=http;AccountName=devstoreaccount1;BlobEndpoint=http://127.0.0.1:10000/devstoreaccount1;",
            ["AWS_ENDPOINT_URL"] = "http://127.0.0.1:4566",
            ["AWS_ACCESS_KEY_ID"] = "accessKey",
            ["LocalStack__Config__LocalStackHost"] = "127.0.0.1",
        };

        await Assert.That(() => AzureIdentitySentinel.InspectEnvironment("mixed-worker", env, isContainer: true)).ThrowsNothing();
    }
}
