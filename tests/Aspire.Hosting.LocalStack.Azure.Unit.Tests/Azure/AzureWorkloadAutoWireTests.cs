using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Aspire.Hosting.LocalStack.Azure.Floci;

namespace Aspire.Hosting.LocalStack.Azure.Unit.Tests.Azure;

/// <summary>
/// Verifies that <c>AddFlociForAzure</c> and <c>AddLocalStackForAzure</c> wire Azure-path workload identity,
/// caller-scoped CA trust, inherited host masks, random MSI header secrets, and narrowed sentinel inspection.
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
            .WithEnvironment("SSL_CERT_FILE", "/custom/user-ca.pem")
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
            // Host worker uses Aspire's CertificateAuthorityCollection (Append semantics) and keeps user SSL_CERT_FILE intact.
            await Assert.That(hostWorker.Resource.Annotations.OfType<WaitAnnotation>().Select(static w => w.Resource.Name))
                .Contains("floci-az");
            if (OperatingSystem.IsLinux())
            {
                var caAnnotation = hostWorker.Resource.Annotations.OfType<CertificateAuthorityCollectionAnnotation>().LastOrDefault();
                await Assert.That(caAnnotation).IsNotNull();
                await Assert.That(caAnnotation!.CertificateAuthorityCollections).Contains(floci.Resource.CertificateAuthorityCollection);
                await Assert.That(caAnnotation.Scope).IsNull(); // Default Append semantics preserved.
            }

            var hostEnv = await EvaluateEnvironmentAsync(builder.ExecutionContext, hostWorker.Resource);
            await Assert.That(hostEnv[WorkloadIdentity.TokenCredentialsKey]).IsEqualTo("ManagedIdentityCredential");
            await Assert.That(hostEnv[WorkloadIdentity.IdentityHeaderKey]).IsEqualTo(floci.Resource.ManagedIdentityHeaderSecret);
            await Assert.That(hostEnv[WorkloadIdentity.SslCertFileKey]).IsEqualTo("/custom/user-ca.pem");
            var hostExpr = (ReferenceExpression)hostEnv[WorkloadIdentity.IdentityEndpointKey];
            await Assert.That(hostExpr.Format).IsEqualTo("https://127.0.0.1:{0}/msi/token");
            await Assert.That(hostEnv["AZURE_CLIENT_SECRET"]).IsEqualTo(string.Empty);
            await Assert.That(hostEnv["AWS_ENDPOINT_URL"]).IsEqualTo("http://127.0.0.1:4566");

            // Container worker gets container-network MSI expression + read-only CA bind mount + SSL_CERT_FILE.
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
    public async Task Azurite_Only_And_Unrelated_Workloads_With_Azure_Client_Secret_Are_Not_Rejected()
    {
        var builder = AzureTestApplicationBuilder.CreateRunBuilder();
        builder.AddFlociForAzure("floci-az");
        var azurite = builder.AddAzureStorage("azurite").RunAsEmulator();
        var azuriteBlobs = azurite.AddBlobs("azurite-blobs");

        var azuriteWorker = builder.AddContainer("azurite-worker", "mcr.microsoft.com/dotnet/aspnet:10.0")
            .WithEnvironment("AZURE_CLIENT_SECRET", "local-other-secret")
            .WithEnvironment("AZURE_TOKEN_CREDENTIALS", "EnvironmentCredential")
            .WithReference(azuriteBlobs);
        var unrelatedContainer = builder.AddContainer("unrelated", "redis:7")
            .WithEnvironment("AZURE_CLIENT_SECRET", "unrelated-secret")
            .WithEnvironment("AZURE_AUTHORITY_HOST", "https://127.0.0.1:9/");
        var plainHost = builder.AddExecutable("plain-host", "dotnet", ".")
            .WithEnvironment("AZURE_TOKEN_CREDENTIALS", "EnvironmentCredential");

        await using var app = builder.Build();
        await AzureTestApplicationBuilder.PublishBeforeStartAsync(app);

        var azuriteEnv = await EvaluateEnvironmentAsync(builder.ExecutionContext, azuriteWorker.Resource);
        var unrelatedEnv = await EvaluateEnvironmentAsync(builder.ExecutionContext, unrelatedContainer.Resource);
        var plainEnv = await EvaluateEnvironmentAsync(builder.ExecutionContext, plainHost.Resource);

        await Assert.That(azuriteEnv["AZURE_CLIENT_SECRET"]).IsEqualTo("local-other-secret");
        await Assert.That(unrelatedEnv["AZURE_CLIENT_SECRET"]).IsEqualTo("unrelated-secret");
        await Assert.That(plainEnv["AZURE_TOKEN_CREDENTIALS"]).IsEqualTo("EnvironmentCredential");
    }

    [Test]
    public async Task Azure_Path_Workload_Gets_Inherited_Host_Masks_And_Sentinel_Rejects_EnvironmentCredential()
    {
        var builder = AzureTestApplicationBuilder.CreateRunBuilder();
        builder.AddLocalStackForAzure("ls-az");
        var adoptedStorage = builder.AddAzureStorage("adopted-storage");
        var adoptedBlobs = adoptedStorage.AddBlobs("adopted-blobs");

        var hostWorker = builder.AddExecutable("azure-host-worker", "dotnet", ".")
            .WithReference(adoptedBlobs);
        var badSelectorWorker = builder.AddExecutable("bad-selector-worker", "dotnet", ".")
            .WithEnvironment("AZURE_TOKEN_CREDENTIALS", "EnvironmentCredential")
            .WithReference(adoptedBlobs);

        await using var app = builder.Build();
        await AzureTestApplicationBuilder.PublishBeforeStartAsync(app);

        var hostEnv = await EvaluateEnvironmentAsync(builder.ExecutionContext, hostWorker.Resource);
        foreach (var key in WorkloadIdentity.AmbientAzureCredentialKeys)
        {
            await Assert.That(hostEnv[key]).IsEqualTo(string.Empty);
        }

        var error = await Assert.ThrowsAsync<DistributedApplicationException>(
            () => EvaluateEnvironmentAsync(builder.ExecutionContext, badSelectorWorker.Resource));
        await Assert.That(error!.Message).Contains("bad-selector-worker").And.Contains("AZURE_TOKEN_CREDENTIALS");
    }

    [Test]
    public async Task Floci_Bundle_Directory_And_File_Use_0755_And_0644_Permissions_On_Unix()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var floci = new FlociAzureResource("perm-test", new FlociAzureHostingOptions());
        try
        {
            var dir = floci.ScopedCaBundleDirectory;
            var dirMode = File.GetUnixFileMode(dir);
            const UnixFileMode expectedDirMode =
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
                | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;
            await Assert.That(dirMode).IsEqualTo(expectedDirMode);

            var samplePem = CreateSelfSignedPem();
            var bundlePath = await FlociAzureCaTrust.WriteScopedCaBundleAsync(dir, samplePem, CancellationToken.None);
            var fileMode = File.GetUnixFileMode(bundlePath);
            const UnixFileMode expectedFileMode =
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead;
            await Assert.That(fileMode).IsEqualTo(expectedFileMode);
        }
        finally
        {
            floci.CleanupScopedCaBundleDirectory();
        }
    }

    [Test]
    [Arguments(true, false, false)]
    [Arguments(false, true, false)]
    [Arguments(false, false, true)]
    public async Task Floci_Emits_One_Startup_Warning_And_Skips_Ca_Attachment_When_Host_Trust_Is_Unsupported(
        bool simulateWindows,
        bool simulateMacOs,
        bool explicitScopeNone)
    {
        var builder = AzureTestApplicationBuilder.CreateRunBuilder();
        var floci = builder.AddFlociForAzure("floci-az");
        var storage = builder.AddAzureStorage("storage");
        var blobs = storage.AddBlobs("blobs");
        var worker = builder.AddExecutable("host-app", "dotnet", ".").WithReference(blobs);
        if (explicitScopeNone)
        {
            worker.WithCertificateTrustScope(CertificateTrustScope.None);
        }

        var logger = Substitute.For<ILogger>();
        logger.IsEnabled(LogLevel.Warning).Returns(true);

        var model = new DistributedApplicationModel(builder.Resources);
        AzureBridge.AdoptEligibleResources(model, floci.Resource);
        AzureWorkloadAutoWire.WireAndInspectModel(
            builder,
            model,
            floci.Resource,
            logger,
            isWindows: () => simulateWindows,
            isMacOs: () => simulateMacOs);
        // Repeat call must not emit a duplicate warning.
        AzureWorkloadAutoWire.WireAndInspectModel(
            builder,
            model,
            floci.Resource,
            logger,
            isWindows: () => simulateWindows,
            isMacOs: () => simulateMacOs);

        var warnings = logger.ReceivedCalls()
            .Where(static call => call.GetMethodInfo().Name == nameof(ILogger.Log) && call.GetArguments()[0] is LogLevel.Warning)
            .Select(static call => call.GetArguments()[2]?.ToString())
            .OfType<string>()
            .ToArray();

        await Assert.That(warnings).HasSingleItem();
        await Assert.That(warnings[0]).Contains("host-app").And.Contains("floci-az");
        var caCollections = worker.Resource.Annotations.OfType<CertificateAuthorityCollectionAnnotation>()
            .SelectMany(static a => a.CertificateAuthorityCollections)
            .ToArray();
        await Assert.That(caCollections).DoesNotContain(floci.Resource.CertificateAuthorityCollection);
    }

    [Test]
    public async Task Floci_Container_Logs_Warning_When_Replacing_User_SslCertFile()
    {
        var builder = AzureTestApplicationBuilder.CreateRunBuilder();
        var floci = builder.AddFlociForAzure("floci-az");
        var storage = builder.AddAzureStorage("storage");
        var blobs = storage.AddBlobs("blobs");
        var container = builder.AddContainer("worker-container", "mcr.microsoft.com/dotnet/aspnet:10.0")
            .WithEnvironment("SSL_CERT_FILE", "/user/custom/ca.pem")
            .WithReference(blobs);

        await using var app = builder.Build();
        await AzureTestApplicationBuilder.PublishBeforeStartAsync(app);

        try
        {
            var logger = Substitute.For<ILogger>();
            logger.IsEnabled(LogLevel.Warning).Returns(true);
            var context = new EnvironmentCallbackContext(builder.ExecutionContext, container.Resource)
            {
                Logger = logger,
            };
            foreach (var callback in container.Resource.Annotations.OfType<EnvironmentCallbackAnnotation>())
            {
                await callback.Callback(context);
            }

            await Assert.That(context.EnvironmentVariables[WorkloadIdentity.SslCertFileKey])
                .IsEqualTo(FlociAzureResource.ContainerScopedCaBundlePath);
            var warnings = logger.ReceivedCalls()
                .Where(static call => call.GetMethodInfo().Name == nameof(ILogger.Log) && call.GetArguments()[0] is LogLevel.Warning)
                .Select(static call => call.GetArguments()[2]?.ToString())
                .OfType<string>()
                .ToArray();
            await Assert.That(warnings).HasSingleItem();
            await Assert.That(warnings[0]).Contains("worker-container").And.Contains("SSL_CERT_FILE");
            await Assert.That(warnings[0]).DoesNotContain("/user/custom/ca.pem");
        }
        finally
        {
            floci.Resource.CleanupScopedCaBundleDirectory();
        }
    }

    [Test]
    public async Task Floci_Msi_Header_Secret_Is_Random_Per_Run_And_Never_Logged()
    {
        var firstBuilder = AzureTestApplicationBuilder.CreateRunBuilder();
        var firstLogger = Substitute.For<ILogger<DistributedApplication>>();
        firstLogger.IsEnabled(Arg.Any<LogLevel>()).Returns(true);
        firstBuilder.Services.AddSingleton(firstLogger);
        var first = firstBuilder.AddFlociForAzure("floci-az");

        var secondBuilder = AzureTestApplicationBuilder.CreateRunBuilder();
        var second = secondBuilder.AddFlociForAzure("floci-az");

        await Assert.That(first.Resource.ManagedIdentityHeaderSecret).IsNotEqualTo(second.Resource.ManagedIdentityHeaderSecret);
        await Assert.That(first.Resource.ManagedIdentityHeaderSecret.Length).IsEqualTo(64);
        await Assert.That(first.Resource.ManagedIdentityHeaderSecret).DoesNotContain("floci-az");

        await using var app = firstBuilder.Build();
        await AzureTestApplicationBuilder.PublishBeforeStartAsync(app);

        var loggedMessages = firstLogger.ReceivedCalls()
            .Where(static call => call.GetMethodInfo().Name == nameof(ILogger.Log))
            .Select(static call => call.GetArguments()[2]?.ToString())
            .OfType<string>()
            .ToArray();
        await Assert.That(loggedMessages.Where(msg => msg.Contains(first.Resource.ManagedIdentityHeaderSecret, StringComparison.Ordinal)))
            .IsEmpty();
    }

    private static string CreateSelfSignedPem()
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=unit-test-ca", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        return cert.ExportCertificatePem();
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
