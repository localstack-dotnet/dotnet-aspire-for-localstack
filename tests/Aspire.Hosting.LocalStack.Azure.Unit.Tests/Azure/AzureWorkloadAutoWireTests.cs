namespace Aspire.Hosting.LocalStack.Azure.Unit.Tests.Azure;

/// <summary>
/// Verifies that <c>AddFlociForAzure</c> and <c>AddLocalStackForAzure</c> wire Azure-path workload identity,
/// caller-scoped CA trust, inherited host masks, random MSI header secrets, and narrowed sentinel inspection.
/// </summary>
public class AzureWorkloadAutoWireTests
{
    private const string InheritedKey = "AZURE_USERNAME";

    [Test]
    [NotInParallel]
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

        var previous = Environment.GetEnvironmentVariable(InheritedKey);
        Environment.SetEnvironmentVariable(InheritedKey, "of-the-shell");
        try
        {
            await AssertHostWorkerWiredAsync(builder.ExecutionContext, floci.Resource, hostWorker.Resource);
            await AssertContainerWorkerWiredAsync(builder.ExecutionContext, floci.Resource, containerWorker.Resource);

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
            Environment.SetEnvironmentVariable(InheritedKey, previous);
            floci.Resource.CleanupScopedCaBundleDirectory();
        }
    }

    [Test]
    public async Task AddFlociForAzure_Attaches_Ca_Collection_To_Linux_ProjectResource_And_Warns_On_Unsupported_Host_Type()
    {
        var builder = AzureTestApplicationBuilder.CreateRunBuilder();
        var floci = builder.AddFlociForAzure("floci-az");
        var adoptedBlobs = builder.AddAzureStorage("adopted-storage").AddBlobs("adopted-blobs");

        var projectWorker = builder.AddResource(new ProjectResource("project-app")).WithReference(adoptedBlobs);
        var customHost = builder.AddResource(new CustomEnvironmentHostResource("custom-host")).WithReference(adoptedBlobs);

        var model = new DistributedApplicationModel(builder.Resources);
        AzureBridge.AdoptEligibleResources(model, floci.Resource);
        AzureWorkloadAutoWire.WireAndInspectModel(
            builder,
            model,
            floci.Resource,
            isWindows: static () => false,
            isMacOs: static () => false);

        var projectCa = projectWorker.Resource.Annotations.OfType<CertificateAuthorityCollectionAnnotation>().LastOrDefault();
        await Assert.That(projectCa).IsNotNull();
        await Assert.That(projectCa!.CertificateAuthorityCollections).Contains(floci.Resource.CertificateAuthorityCollection);
        await Assert.That(projectCa.Scope).IsNull();

        var warnings = await ReadStartLogAsync(builder, customHost.Resource);
        await Assert.That(warnings).HasSingleItem();
        await Assert.That(warnings[0]).Contains("custom-host").And.Contains(nameof(CustomEnvironmentHostResource));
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
    public async Task WaitOnly_Workloads_On_Floci_Or_Adopted_Storage_Are_Not_Selected_For_Credential_Wiring()
    {
        var builder = AzureTestApplicationBuilder.CreateRunBuilder();
        var floci = builder.AddFlociForAzure("floci-az");
        var adoptedStorage = builder.AddAzureStorage("adopted-storage");

        var waitFlociWorker = builder.AddExecutable("wait-floci", "dotnet", ".")
            .WithEnvironment("AZURE_CLIENT_SECRET", "unrelated-wait-floci")
            .WithEnvironment("AZURE_TOKEN_CREDENTIALS", "EnvironmentCredential")
            .WaitFor(floci);
        var waitStorageWorker = builder.AddExecutable("wait-storage", "dotnet", ".")
            .WithEnvironment("AZURE_CLIENT_SECRET", "unrelated-wait-storage")
            .WaitFor(adoptedStorage);

        await using var app = builder.Build();
        await AzureTestApplicationBuilder.PublishBeforeStartAsync(app);

        var flociWaitEnv = await EvaluateEnvironmentAsync(builder.ExecutionContext, waitFlociWorker.Resource);
        var storageWaitEnv = await EvaluateEnvironmentAsync(builder.ExecutionContext, waitStorageWorker.Resource);

        await Assert.That(flociWaitEnv["AZURE_CLIENT_SECRET"]).IsEqualTo("unrelated-wait-floci");
        await Assert.That(flociWaitEnv["AZURE_TOKEN_CREDENTIALS"]).IsEqualTo("EnvironmentCredential");
        await Assert.That(flociWaitEnv.ContainsKey(WorkloadIdentity.IdentityEndpointKey)).IsFalse();
        await Assert.That(flociWaitEnv.ContainsKey(WorkloadIdentity.IdentityHeaderKey)).IsFalse();

        await Assert.That(storageWaitEnv["AZURE_CLIENT_SECRET"]).IsEqualTo("unrelated-wait-storage");
        await Assert.That(storageWaitEnv.ContainsKey(WorkloadIdentity.IdentityEndpointKey)).IsFalse();
    }

    [Test]
    public async Task CallbackOnly_Azure_Dependency_Is_Not_AutoWired_Unless_Explicit_Emulator_Reference_Is_Added()
    {
        var builder = AzureTestApplicationBuilder.CreateRunBuilder();
        var floci = builder.AddFlociForAzure("floci-az");
        var adoptedBlobs = builder.AddAzureStorage("adopted-storage").AddBlobs("adopted-blobs");

        // Consumes an adopted Azure output only inside a deferred callback: carries no Reference relationship.
        var callbackOnly = builder.AddExecutable("callback-only", "dotnet", ".")
            .WithEnvironment("AZURE_CLIENT_SECRET", "keep-callback-only")
            .WithEnvironment("AZURE_TOKEN_CREDENTIALS", "EnvironmentCredential")
            .WithEnvironment(ctx => ctx.EnvironmentVariables["CUSTOM_BLOB_CONN"] = adoptedBlobs.Resource.ConnectionStringExpression);

        // Same deferred callback plus explicit WithReference(floci) opt-in marker.
        var callbackOptIn = builder.AddExecutable("callback-opt-in", "dotnet", ".")
            .WithEnvironment("AZURE_CLIENT_SECRET", "mask-opt-in")
            .WithEnvironment(ctx => ctx.EnvironmentVariables["CUSTOM_BLOB_CONN"] = adoptedBlobs.Resource.ConnectionStringExpression)
            .WithReference(floci);

        await using var app = builder.Build();
        await AzureTestApplicationBuilder.PublishBeforeStartAsync(app);

        // Callback-only workload is untouched: no Floci wait, no CA, no MSI, unrelated settings intact.
        await Assert.That(callbackOnly.Resource.Annotations.OfType<WaitAnnotation>()).IsEmpty();
        await Assert.That(callbackOnly.Resource.Annotations.OfType<CertificateAuthorityCollectionAnnotation>()).IsEmpty();
        var callbackOnlyEnv = await EvaluateEnvironmentAsync(builder.ExecutionContext, callbackOnly.Resource);
        await Assert.That(callbackOnlyEnv["AZURE_CLIENT_SECRET"]).IsEqualTo("keep-callback-only");
        await Assert.That(callbackOnlyEnv["AZURE_TOKEN_CREDENTIALS"]).IsEqualTo("EnvironmentCredential");
        await Assert.That(callbackOnlyEnv.ContainsKey(WorkloadIdentity.IdentityEndpointKey)).IsFalse();
        await Assert.That(callbackOnlyEnv.ContainsKey(WorkloadIdentity.IdentityHeaderKey)).IsFalse();

        // Explicit WithReference(floci) opts in: gets wait, CA on Linux, MSI identity, and masked secret.
        await Assert.That(callbackOptIn.Resource.Annotations.OfType<WaitAnnotation>().Select(static w => w.Resource.Name))
            .Contains("floci-az");
        if (OperatingSystem.IsLinux())
        {
            var caAnnotation = callbackOptIn.Resource.Annotations.OfType<CertificateAuthorityCollectionAnnotation>().LastOrDefault();
            await Assert.That(caAnnotation).IsNotNull();
            await Assert.That(caAnnotation!.CertificateAuthorityCollections).Contains(floci.Resource.CertificateAuthorityCollection);
        }

        var optInEnv = await EvaluateEnvironmentAsync(builder.ExecutionContext, callbackOptIn.Resource);
        await Assert.That(optInEnv[WorkloadIdentity.TokenCredentialsKey]).IsEqualTo("ManagedIdentityCredential");
        await Assert.That(optInEnv[WorkloadIdentity.IdentityHeaderKey]).IsEqualTo(floci.Resource.ManagedIdentityHeaderSecret);
        await Assert.That(optInEnv.GetValueOrDefault("AZURE_CLIENT_SECRET")).IsNotEqualTo("mask-opt-in");
    }

    [Test]
    public async Task Deep_Child_More_Than_Seven_Parent_Edges_Below_Adopted_Storage_Is_Selected_And_Cyclic_Parents_Terminate()
    {
        var builder = AzureTestApplicationBuilder.CreateRunBuilder();
        var floci = builder.AddFlociForAzure("floci-az");
        var adoptedStorage = builder.AddAzureStorage("adopted-storage");

        IResource current = adoptedStorage.Resource;
        for (var i = 1; i <= 9; i++)
        {
            current = new NestedChildResource($"child-{i}", current);
        }

        var deepWorker = builder.AddExecutable("deep-worker", "dotnet", ".")
            .WithReferenceRelationship(current);

        var cyclicA = new CyclicParentResource("cycle-a");
        var cyclicB = new CyclicParentResource("cycle-b") { Parent = cyclicA };
        cyclicA.Parent = cyclicB;
        var cyclicWorker = builder.AddExecutable("cyclic-worker", "dotnet", ".")
            .WithEnvironment("AZURE_CLIENT_SECRET", "keep-cyclic")
            .WithReferenceRelationship(cyclicA);

        await using var app = builder.Build();
        await AzureTestApplicationBuilder.PublishBeforeStartAsync(app);

        var deepEnv = await EvaluateEnvironmentAsync(builder.ExecutionContext, deepWorker.Resource);
        await Assert.That(deepEnv[WorkloadIdentity.TokenCredentialsKey]).IsEqualTo("ManagedIdentityCredential");
        await Assert.That(deepEnv[WorkloadIdentity.IdentityHeaderKey]).IsEqualTo(floci.Resource.ManagedIdentityHeaderSecret);

        var cyclicEnv = await EvaluateEnvironmentAsync(builder.ExecutionContext, cyclicWorker.Resource);
        await Assert.That(cyclicEnv["AZURE_CLIENT_SECRET"]).IsEqualTo("keep-cyclic");
        await Assert.That(cyclicEnv.ContainsKey(WorkloadIdentity.IdentityEndpointKey)).IsFalse();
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
        var blankSelectorWorker = builder.AddExecutable("blank-selector-worker", "dotnet", ".")
            .WithEnvironment("AZURE_TOKEN_CREDENTIALS", string.Empty)
            .WithReference(adoptedBlobs);
        var containerWorker = builder.AddContainer("azure-container-worker", "mcr.microsoft.com/dotnet/aspnet:10.0")
            .WithReference(adoptedBlobs);
        var badSelectorWorker = builder.AddExecutable("bad-selector-worker", "dotnet", ".")
            .WithEnvironment("AZURE_TOKEN_CREDENTIALS", "EnvironmentCredential")
            .WithReference(adoptedBlobs);

        await using var app = builder.Build();
        await AzureTestApplicationBuilder.PublishBeforeStartAsync(app);

        // Without a selector, DefaultAzureCredential tries developer tools and the machine's managed identity.
        foreach (var worker in new[] { hostWorker, blankSelectorWorker })
        {
            var hostEnv = await EvaluateEnvironmentAsync(builder.ExecutionContext, worker.Resource);
            await Assert.That(hostEnv[WorkloadIdentity.TokenCredentialsKey]).IsEqualTo("ManagedIdentityCredential");
            await Assert.That(((ReferenceExpression)hostEnv[WorkloadIdentity.IdentityEndpointKey]).ValueExpression).IsEqualTo("{ls-az.bindings.identity.url}/msi/token");
            await Assert.That(hostEnv.ContainsKey(WorkloadIdentity.IdentityHeaderKey)).IsTrue();
            await Assert.That(hostEnv.Keys.Intersect(WorkloadIdentity.AmbientAzureCredentialKeys, StringComparer.Ordinal))
                .IsEquivalentTo(WorkloadIdentity.AmbientAzureCredentialKeys.Where(static key => Environment.GetEnvironmentVariable(key) is not null));
        }

        var containerEnv = await EvaluateEnvironmentAsync(builder.ExecutionContext, containerWorker.Resource);
        await Assert.That(containerEnv[WorkloadIdentity.TokenCredentialsKey]).IsEqualTo("ManagedIdentityCredential");
        // An image can carry an identity. LocalStack takes any client ID, and Go's client refuses an empty one.
        await Assert.That(containerEnv.Keys).DoesNotContain("AZURE_CLIENT_ID");
        foreach (var key in WorkloadIdentity.AmbientAzureCredentialKeys.Except(["AZURE_CLIENT_ID"], StringComparer.Ordinal))
        {
            await Assert.That(containerEnv[key]).IsEqualTo(string.Empty);
        }

        var error = await Assert.ThrowsAsync<DistributedApplicationException>(
            () => EvaluateEnvironmentAsync(builder.ExecutionContext, badSelectorWorker.Resource));
        await Assert.That(error!.Message).Contains("bad-selector-worker").And.Contains("AZURE_TOKEN_CREDENTIALS");
    }

    [Test]
    [NotInParallel]
    public async Task LocalStack_Host_Workload_Rejects_Inherited_Disallowed_Azure_Token_Credentials_Selector()
    {
        var previous = Environment.GetEnvironmentVariable(WorkloadIdentity.TokenCredentialsKey);
        try
        {
            Environment.SetEnvironmentVariable(WorkloadIdentity.TokenCredentialsKey, "AzureCliCredential");

            var builder = AzureTestApplicationBuilder.CreateRunBuilder();
            builder.AddLocalStackForAzure("ls-az");
            var adoptedBlobs = builder.AddAzureStorage("adopted-storage").AddBlobs("adopted-blobs");

            var inheritedWorker = builder.AddExecutable("inherited-selector-worker", "dotnet", ".")
                .WithReference(adoptedBlobs);
            var explicitExactWorker = builder.AddExecutable("explicit-exact-worker", "dotnet", ".")
                .WithEnvironment(WorkloadIdentity.TokenCredentialsKey, "WorkloadIdentityCredential")
                .WithReference(adoptedBlobs);
            var mixedCaseModelWorker = builder.AddExecutable("mixed-case-model-worker", "dotnet", ".")
                .WithEnvironment("azure_token_credentials", "WorkloadIdentityCredential")
                .WithReference(adoptedBlobs);
            var nonInheritingWorker = builder.AddResource(new CustomEnvironmentHostResource("non-inheriting-worker"))
                .WithReference(adoptedBlobs);

            await using var app = builder.Build();
            await AzureTestApplicationBuilder.PublishBeforeStartAsync(app);

            // Executable inheriting AppHost env with no model key is rejected.
            var error = await Assert.ThrowsAsync<DistributedApplicationException>(
                () => EvaluateEnvironmentAsync(builder.ExecutionContext, inheritedWorker.Resource));
            await Assert.That(error!.Message)
                .Contains("inherited-selector-worker")
                .And.Contains(WorkloadIdentity.TokenCredentialsKey);

            // Exact-key model override shadows the inherited selector and passes.
            var exactEnv = await EvaluateEnvironmentAsync(builder.ExecutionContext, explicitExactWorker.Resource);
            await Assert.That(exactEnv[WorkloadIdentity.TokenCredentialsKey]).IsEqualTo("WorkloadIdentityCredential");

            // On Linux/macOS (case-sensitive env), a mixed-case model key does NOT shadow AZURE_TOKEN_CREDENTIALS.
            if (!OperatingSystem.IsWindows())
            {
                var mixedCaseError = await Assert.ThrowsAsync<DistributedApplicationException>(
                    () => EvaluateEnvironmentAsync(builder.ExecutionContext, mixedCaseModelWorker.Resource));
                await Assert.That(mixedCaseError!.Message)
                    .Contains("mixed-case-model-worker")
                    .And.Contains(WorkloadIdentity.TokenCredentialsKey);
            }

            // A non-inheriting resource type is not checked against the AppHost process environment.
            var nonInheritingEnv = await EvaluateEnvironmentAsync(builder.ExecutionContext, nonInheritingWorker.Resource);
            await Assert.That(nonInheritingEnv[WorkloadIdentity.TokenCredentialsKey]).IsEqualTo("EnvironmentCredential");
        }
        finally
        {
            Environment.SetEnvironmentVariable(WorkloadIdentity.TokenCredentialsKey, previous);
        }
    }

    [Test]
    [Arguments(true, false, false, false, "Run 'aspire certs trust'")]
    [Arguments(true, false, false, true, "Run 'aspire certs trust'")]
    [Arguments(false, true, false, false, "Run 'aspire certs trust'")]
    [Arguments(false, false, true, false, "Remove that setting")]
    public async Task Floci_Emits_One_Startup_Warning_And_Skips_Ca_Attachment_When_Host_Trust_Is_Unsupported(
        bool simulateWindows,
        bool simulateMacOs,
        bool explicitScopeNone,
        bool useProjectResource,
        string expectedWayOut)
    {
        var builder = AzureTestApplicationBuilder.CreateRunBuilder();
        var floci = builder.AddFlociForAzure("floci-az");
        var blobs = builder.AddAzureStorage("storage").AddBlobs("blobs");

        IResource workerResource;
        if (useProjectResource)
        {
            var project = builder.AddResource(new ProjectResource("host-app")).WithReference(blobs);
            if (explicitScopeNone)
            {
                project.WithCertificateTrustScope(CertificateTrustScope.None);
            }

            workerResource = project.Resource;
        }
        else
        {
            var executable = builder.AddExecutable("host-app", "dotnet", ".").WithReference(blobs);
            if (explicitScopeNone)
            {
                executable.WithCertificateTrustScope(CertificateTrustScope.None);
            }

            workerResource = executable.Resource;
        }

        var model = new DistributedApplicationModel(builder.Resources);
        AzureBridge.AdoptEligibleResources(model, floci.Resource);
        AzureWorkloadAutoWire.WireAndInspectModel(
            builder, model, floci.Resource, () => simulateWindows, () => simulateMacOs, static () => false);
        // Repeat call must not emit a duplicate warning.
        AzureWorkloadAutoWire.WireAndInspectModel(
            builder, model, floci.Resource, () => simulateWindows, () => simulateMacOs, static () => false);

        var warnings = await ReadStartLogAsync(builder, workerResource);
        await Assert.That(warnings).HasSingleItem();
        await Assert.That(warnings[0]).Contains("host-app").And.Contains("floci-az").And.Contains(expectedWayOut);

        var caCollections = workerResource.Annotations.OfType<CertificateAuthorityCollectionAnnotation>()
            .SelectMany(static a => a.CertificateAuthorityCollections)
            .ToArray();
        await Assert.That(caCollections).DoesNotContain(floci.Resource.CertificateAuthorityCollection);
        if (explicitScopeNone)
        {
            var scope = workerResource.Annotations.OfType<CertificateAuthorityCollectionAnnotation>().Last().Scope;
            await Assert.That(scope).IsEqualTo(CertificateTrustScope.None);
        }
    }

    [Test]
    [Arguments(true, false)]
    [Arguments(false, true)]
    public async Task Floci_Emits_No_Warning_For_A_DotNet_Program_When_The_System_Trusts_Its_Certificate(bool simulateWindows, bool simulateMacOs)
    {
        var builder = AzureTestApplicationBuilder.CreateRunBuilder();
        var floci = builder.AddFlociForAzure("floci-az");
        var blobs = builder.AddAzureStorage("storage").AddBlobs("blobs");
        var app = builder.AddExecutable("host-app", "dotnet", ".").WithReference(blobs);
        var model = new DistributedApplicationModel(builder.Resources);
        AzureBridge.AdoptEligibleResources(model, floci.Resource);

        AzureWorkloadAutoWire.WireAndInspectModel(
            builder, model, floci.Resource, () => simulateWindows, () => simulateMacOs, static () => true);

        await Assert.That(await ReadStartLogAsync(builder, app.Resource)).IsEmpty();
    }

    [Test]
    public async Task Floci_Host_Preserves_Default_Append_And_Explicit_Override_Or_System_Scopes_With_Floci_Collection()
    {
        var builder = AzureTestApplicationBuilder.CreateRunBuilder();
        var floci = builder.AddFlociForAzure("floci-az");
        var blobs = builder.AddAzureStorage("storage").AddBlobs("blobs");

        var defaultAppend = builder.AddExecutable("default-append", "dotnet", ".")
            .WithReference(blobs);
        var overrideScope = builder.AddExecutable("override-scope", "dotnet", ".")
            .WithCertificateTrustScope(CertificateTrustScope.Override)
            .WithReference(blobs);
        var systemScope = builder.AddExecutable("system-scope", "dotnet", ".")
            .WithCertificateTrustScope(CertificateTrustScope.System)
            .WithReference(blobs);

        var model = new DistributedApplicationModel(builder.Resources);
        AzureBridge.AdoptEligibleResources(model, floci.Resource);
        AzureWorkloadAutoWire.WireAndInspectModel(
            builder, model, floci.Resource, isWindows: static () => false, isMacOs: static () => false);

        var appendCa = defaultAppend.Resource.Annotations.OfType<CertificateAuthorityCollectionAnnotation>().Last();
        await Assert.That(appendCa.Scope).IsNull();
        await Assert.That(appendCa.CertificateAuthorityCollections).Contains(floci.Resource.CertificateAuthorityCollection);

        var overrideCa = overrideScope.Resource.Annotations.OfType<CertificateAuthorityCollectionAnnotation>().Last();
        await Assert.That(overrideCa.Scope).IsEqualTo(CertificateTrustScope.Override);
        await Assert.That(overrideCa.CertificateAuthorityCollections).Contains(floci.Resource.CertificateAuthorityCollection);

        var systemCa = systemScope.Resource.Annotations.OfType<CertificateAuthorityCollectionAnnotation>().Last();
        await Assert.That(systemCa.Scope).IsEqualTo(CertificateTrustScope.System);
        await Assert.That(systemCa.CertificateAuthorityCollections).Contains(floci.Resource.CertificateAuthorityCollection);
    }

    [Test]
    public async Task Floci_Container_Logs_Warning_When_Replacing_User_SslCertFile()
    {
        var builder = AzureTestApplicationBuilder.CreateRunBuilder();
        var floci = builder.AddFlociForAzure("floci-az");
        var blobs = builder.AddAzureStorage("storage").AddBlobs("blobs");
        var container = builder.AddContainer("worker-container", "mcr.microsoft.com/dotnet/aspnet:10.0")
            .WithEnvironment("SSL_CERT_FILE", "/user/custom/ca.pem")
            .WithReference(blobs);

        await using var app = builder.Build();
        await AzureTestApplicationBuilder.PublishBeforeStartAsync(app);

        try
        {
            var logger = CreateWarningLogger();
            var env = await EvaluateEnvironmentAsync(builder.ExecutionContext, container.Resource, logger);

            await Assert.That(env[WorkloadIdentity.SslCertFileKey])
                .IsEqualTo(FlociAzureResource.ContainerScopedCaBundlePath);
            var warnings = GetWarningMessages(logger);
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
    public async Task Floci_Msi_Header_Secret_Is_Random_Per_Run_And_Omitted_From_Package_Logs()
    {
        // The secret is random per run and per resource and is never logged by this package.
        // Like every Aspire resource environment secret, it flows into the participating resources'
        // environment snapshot sent to the dashboard, where environment values are masked by default.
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

    private static async Task AssertHostWorkerWiredAsync(
        DistributedApplicationExecutionContext executionContext,
        FlociAzureResource floci,
        ExecutableResource hostWorker)
    {
        await Assert.That(hostWorker.Annotations.OfType<WaitAnnotation>().Select(static w => w.Resource.Name))
            .Contains("floci-az");
        if (OperatingSystem.IsLinux())
        {
            var caAnnotation = hostWorker.Annotations.OfType<CertificateAuthorityCollectionAnnotation>().LastOrDefault();
            await Assert.That(caAnnotation).IsNotNull();
            await Assert.That(caAnnotation!.CertificateAuthorityCollections).Contains(floci.CertificateAuthorityCollection);
            await Assert.That(caAnnotation.Scope).IsNull();
        }

        var hostEnv = await EvaluateEnvironmentAsync(executionContext, hostWorker);
        await Assert.That(hostEnv.GetValueOrDefault(WorkloadIdentity.TokenCredentialsKey)).IsEqualTo("ManagedIdentityCredential");
        await Assert.That(hostEnv[WorkloadIdentity.IdentityHeaderKey]).IsEqualTo(floci.ManagedIdentityHeaderSecret);
        await Assert.That(hostEnv[WorkloadIdentity.SslCertFileKey]).IsEqualTo("/custom/user-ca.pem");
        var hostExpr = (ReferenceExpression)hostEnv[WorkloadIdentity.IdentityEndpointKey];
        await Assert.That(hostExpr.Format).IsEqualTo("https://127.0.0.1:{0}/msi/token");
        // An absent key lets the process inherit the AppHost's own value. Go refuses a key that is present and empty.
        foreach (var key in WorkloadIdentity.AmbientAzureCredentialKeys)
        {
            await Assert.That(hostEnv.GetValueOrDefault(key)).IsEqualTo(Environment.GetEnvironmentVariable(key) is null ? null : string.Empty).Because(key);
        }

        await Assert.That(hostEnv["AWS_ENDPOINT_URL"]).IsEqualTo("http://127.0.0.1:4566");
    }

    private static async Task AssertContainerWorkerWiredAsync(
        DistributedApplicationExecutionContext executionContext,
        FlociAzureResource floci,
        ContainerResource containerWorker)
    {
        await Assert.That(containerWorker.Annotations.OfType<WaitAnnotation>().Select(static w => w.Resource.Name))
            .Contains("floci-az");
        var caMounts = containerWorker.Annotations.OfType<ContainerMountAnnotation>()
            .Where(static mount => string.Equals(mount.Target, FlociAzureResource.ContainerScopedCaMountPath, StringComparison.Ordinal))
            .ToArray();
        await Assert.That(caMounts).HasSingleItem();
        await Assert.That(caMounts[0].IsReadOnly).IsTrue();
        await Assert.That(caMounts[0].Source).IsEqualTo(floci.ScopedCaBundleDirectory);

        var containerEnv = await EvaluateEnvironmentAsync(executionContext, containerWorker);
        await Assert.That(containerEnv.GetValueOrDefault(WorkloadIdentity.TokenCredentialsKey)).IsEqualTo("ManagedIdentityCredential");
        await Assert.That(containerEnv[WorkloadIdentity.IdentityHeaderKey]).IsEqualTo(floci.ManagedIdentityHeaderSecret);
        await Assert.That(containerEnv[WorkloadIdentity.SslCertFileKey]).IsEqualTo(FlociAzureResource.ContainerScopedCaBundlePath);
        var containerExpr = (ReferenceExpression)containerEnv[WorkloadIdentity.IdentityEndpointKey];
        await Assert.That(containerExpr.Format).IsEqualTo("https://floci-az.dev.internal:{0}/msi/token");
        foreach (var key in WorkloadIdentity.AmbientAzureCredentialKeys)
        {
            await Assert.That(containerEnv.ContainsKey(key)).IsFalse();
        }

        await Assert.That(containerEnv["AWS_REGION"]).IsEqualTo("eu-central-1");
    }

    /// <summary>Starts the program as far as the wait for the emulator, and reads what stands in its own log then.</summary>
    private static async Task<List<string>> ReadStartLogAsync(IDistributedApplicationBuilder builder, IResource program)
    {
        await using var app = builder.Build();
        await Assert.ThrowsAsync<OperationCanceledException>(() => app.Services.GetRequiredService<IDistributedApplicationEventing>()
            .PublishAsync(new BeforeResourceStartedEvent(program, app.Services), new CancellationToken(canceled: true)));

        var logs = app.Services.GetRequiredService<ResourceLoggerService>();
        logs.Complete(program);
        List<string> lines = [];
        await foreach (var batch in logs.WatchAsync(program).WithCancellation(CancellationToken.None))
        {
            lines.AddRange(batch.Select(static line => line.Content));
        }

        return lines;
    }

    private static ILogger CreateWarningLogger()
    {
        var logger = Substitute.For<ILogger>();
        logger.IsEnabled(LogLevel.Warning).Returns(true);
        return logger;
    }

    private static string[] GetWarningMessages(ILogger logger) =>
        [
            .. logger.ReceivedCalls()
                .Where(static call => call.GetMethodInfo().Name == nameof(ILogger.Log) && call.GetArguments()[0] is LogLevel.Warning)
                .Select(static call => call.GetArguments()[2]?.ToString())
                .OfType<string>(),
        ];

    private static async Task<Dictionary<string, object>> EvaluateEnvironmentAsync(
        DistributedApplicationExecutionContext executionContext,
        IResource resource,
        ILogger? logger = null)
    {
        var context = new EnvironmentCallbackContext(executionContext, resource)
        {
            Logger = logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance,
        };
        foreach (var callback in resource.Annotations.OfType<EnvironmentCallbackAnnotation>())
        {
            await callback.Callback(context);
        }

        return context.EnvironmentVariables;
    }

    private sealed class CustomEnvironmentHostResource(string name) : Resource(name), IResourceWithEnvironment;

    private sealed class NestedChildResource(string name, IResource parent) : Resource(name), IResourceWithParent
    {
        public IResource Parent { get; } = parent;
    }

    private sealed class CyclicParentResource(string name) : Resource(name), IResourceWithParent
    {
        public IResource Parent { get; set; } = null!;
    }
}
