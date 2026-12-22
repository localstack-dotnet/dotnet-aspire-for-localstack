using Aspire.Hosting.LocalStack.Azure.Floci;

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
    [Arguments("IDENTITY_ENDPOINT", "http://169.254.169.254/metadata/identity/oauth2/token")]
    [Arguments("ConnectionStrings__blobs", "https://realacct.blob.core.windows.net/")]
    [Arguments("ConnectionStrings__blobs", "DefaultEndpointsProtocol=https;AccountName=realacct;BlobEndpoint=https://realacct.blob.core.windows.net/")]
    [Arguments("ConnectionStrings__blobs", "DefaultEndpointsProtocol=https;AccountName=realacct;AccountKey=cHJvYmU=;EndpointSuffix=core.windows.net")]
    [Arguments("ConnectionStrings__blobs", "DefaultEndpointsProtocol=https;AccountName=realacct;AccountKey=cHJvYmU=")]
    [Arguments("ConnectionStrings__blobs", "Endpoint=\"https://realacct.blob.core.windows.net/\";ContainerName=orders")]
    [Arguments("ConnectionStrings__blobs", "https://realacct.z01.blob.storage.azure.net/")]
    [Arguments("ConnectionStrings__cosmos", "AccountEndpoint='https://realacct.documents.azure.com:443/';AccountKey='cHJvYmU='")]
    [Arguments("ConnectionStrings__bus", "realacct.servicebus.windows.net")]
    [Arguments("Aspire__Azure__Storage__Blobs__blobs__ServiceUri", "https://realacct.blob.core.windows.net/")]
    public async Task Sentinel_Rejects_Public_Azure_Endpoints_Without_Leaking_Values(string key, string value)
    {
        var env = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            [key] = value,
        };

        var message = await InspectRejectedAsync("worker", env, isContainer: false);

        await Assert.That(message).Contains("worker").And.Contains(key);
        await Assert.That(message).DoesNotContain(value);
    }

    [Test]
    [Arguments("uri")]
    [Arguments("expression")]
    [Arguments("connection-string")]
    [Arguments("floci-container")]
    public async Task Sentinel_Rejects_Public_Azure_Endpoints_In_Values_That_Are_Not_Strings(string kind)
    {
        var builder = AzureTestApplicationBuilder.CreateRunBuilder();
        builder.Configuration["ConnectionStrings:real"] = "Endpoint=sb://realacct.servicebus.windows.net/;SharedAccessKey=probe";
        var publicAddress = ReferenceExpression.Create($"https://{new UnresolvableValue()}.blob.core.windows.net/");
        object value = kind switch
        {
            "uri" => new Uri("https://realacct.blob.core.windows.net/"),
            "expression" => publicAddress,
            "connection-string" => new ConnectionStringReference(builder.AddConnectionString("real").Resource, optional: false),
            _ => new FlociContainerEndpointValueProvider(publicAddress, builder.AddFlociForAzure("floci-az").Resource),
        };

        var env = new Dictionary<string, object>(StringComparer.Ordinal) { ["ConnectionStrings__blobs"] = value };
        var message = await InspectRejectedAsync("worker", env, isContainer: false);

        await Assert.That(message).Contains("worker").And.Contains("ConnectionStrings__blobs");
        await Assert.That(message).DoesNotContain("realacct");
    }

    [Test]
    [Arguments("AZURE_CLIENT_SECRET")]
    [Arguments("AZURE_TOKEN_CREDENTIALS")]
    public async Task Sentinel_Rejects_Unresolved_Identity_Settings_And_Leaves_Unresolved_Endpoints_Lazy(string key)
    {
        var env = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["ConnectionStrings__blobs"] = ReferenceExpression.Create($"https://127.0.0.1:{new UnresolvableValue()}/acct"),
            ["ConnectionStrings__queues"] = new UnresolvableValue(),
        };
        await Assert.That(() => AzureIdentitySentinel.InspectEnvironment("worker", env, isContainer: false)).ThrowsNothing();

        env[key] = new UnresolvableValue();
        var message = await InspectRejectedAsync("worker", env, isContainer: false);
        await Assert.That(message).Contains("worker").And.Contains(key);
    }

    [Test]
    [Arguments(null, null, true)]
    [Arguments("http://127.0.0.1:4000/token", null, true)]
    [Arguments(null, "local-header", true)]
    [Arguments("http://127.0.0.1:4000/token", "local-header", false)]
    public async Task Sentinel_Allows_ManagedIdentityCredential_Only_With_A_Complete_Local_Endpoint(
        string? endpoint, string? header, bool rejected)
    {
        var env = new Dictionary<string, object>(StringComparer.Ordinal) { ["AZURE_TOKEN_CREDENTIALS"] = "ManagedIdentityCredential" };
        if (endpoint is not null)
        {
            env["IDENTITY_ENDPOINT"] = endpoint;
        }

        if (header is not null)
        {
            env["IDENTITY_HEADER"] = header;
        }

        string? message = null;
        try
        {
            AzureIdentitySentinel.InspectEnvironment("worker", env, isContainer: false);
        }
        catch (DistributedApplicationException error)
        {
            message = error.Message;
        }

        await Assert.That(message is not null).IsEqualTo(rejected);
        if (rejected)
        {
            await Assert.That(message!).Contains("worker").And.Contains("IDENTITY_ENDPOINT").And.Contains("IDENTITY_HEADER");
        }
    }

    [Test]
    [Arguments("EnvironmentCredential", false)]
    [Arguments("EnvironmentCredential", true)]
    [Arguments("prod", false)]
    [Arguments("prod", true)]
    [Arguments("AzureCliCredential", false)]
    [Arguments(" AzureCliCredential ", false)]
    [Arguments("BrokerCredential", false)]
    [Arguments("InteractiveBrowserCredential", false)]
    [Arguments("VisualStudioCredential", false)]
    [Arguments("dev", false)]
    public async Task Sentinel_Rejects_Developer_And_EnvironmentCredential_Selection(string selector, bool isContainer)
    {
        var env = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["AZURE_TOKEN_CREDENTIALS"] = selector,
        };

        var message = await InspectRejectedAsync("worker", env, isContainer);

        await Assert.That(message).Contains("worker").And.Contains("AZURE_TOKEN_CREDENTIALS");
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

        var message = await InspectRejectedAsync("workload", env, isContainer);

        await Assert.That(message).Contains("workload").And.Contains("AZURE_CLIENT_SECRET");
        await Assert.That(message).DoesNotContain("super-secret-sentinel-probe");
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

    private static async Task<string> InspectRejectedAsync(string resourceName, Dictionary<string, object> env, bool isContainer)
    {
        var error = await Assert.That(() => AzureIdentitySentinel.InspectEnvironment(resourceName, env, isContainer))
            .ThrowsExactly<DistributedApplicationException>();
        return error!.Message;
    }

    /// <summary>Stands for a deployment output or an endpoint that is not known when the sentinel runs.</summary>
    private sealed class UnresolvableValue : IValueProvider, IManifestExpressionProvider
    {
        public string ValueExpression => "{unresolved.value}";

        public ValueTask<string?> GetValueAsync(CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("The sentinel must not resolve this value.");
    }
}
