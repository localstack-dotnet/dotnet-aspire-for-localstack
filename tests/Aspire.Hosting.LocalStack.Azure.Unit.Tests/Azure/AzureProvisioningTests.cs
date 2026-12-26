using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aspire.Hosting.Pipelines;
using Azure;
using Azure.Core;
using Azure.ResourceManager;
using TUnit.Assertions.Enums;

namespace Aspire.Hosting.LocalStack.Azure.Unit.Tests.Azure;

public sealed class AzureProvisioningTests
{
    [Test]
    public async Task Upstream_Aspire_ArmClientProvider_Seam_Contract_Matches_Pinned_Assembly()
    {
        var azureAssembly = typeof(ITokenCredentialProvider).Assembly;
        var contractType = azureAssembly.GetType(ArmTargetGuard.ArmClientProviderInterfaceName, throwOnError: false);
        var implType = azureAssembly.GetType(ArmTargetGuard.DefaultArmClientProviderTypeName, throwOnError: false);

        await Assert.That(contractType).IsNotNull();
        await Assert.That(implType).IsNotNull();
        await Assert.That(contractType!.IsAssignableFrom(implType)).IsTrue();

        var field = implType!.GetField(ArmTargetGuard.ArmClientOptionsFieldName, BindingFlags.Instance | BindingFlags.NonPublic);
        await Assert.That(field).IsNotNull();
        await Assert.That(field!.FieldType).IsEqualTo(typeof(ArmClientOptions));

        // Verify the UnsafeAccessor resolves the real singleton ArmClientOptions before any network call.
        var builder = AzureTestApplicationBuilder.CreateRunBuilder();
        builder.AddAzureStorage("storage");
        builder.AddFlociForAzure("floci-az");
        await using var app = builder.Build();

        var options = ArmTargetGuard.ResolveArmClientOptionsOrThrow(app.Services);
        await Assert.That(options).IsNotNull();
    }

    [Test]
    public async Task ArmTargetGuard_Rejects_Unset_Public_NonHttps_Or_Mismatched_Target_Before_Provisioning()
    {
        var expectedFloci = new Uri("https://127.0.0.1:45123");
        var expectedLocalStack = new Uri("https://azure.localhost.localstack.cloud:45124");

        // Unset Environment would fail open to public management.azure.com.
        var unsetOptions = new ArmClientOptions();
        var unsetEx = await Assert.ThrowsAsync<DistributedApplicationException>(() =>
        {
            ArmTargetGuard.VerifyTargetMatchesSelectedEmulatorOrThrow(unsetOptions, expectedFloci, "Floci Azure");
            return Task.CompletedTask;
        });
        await Assert.That(unsetEx!.Message).Contains("Floci Azure").And.Contains("unset");

        // Public ARM environment must be rejected.
        var publicOptions = new ArmClientOptions { Environment = ArmEnvironment.AzurePublicCloud };
        await Assert.ThrowsAsync<DistributedApplicationException>(() =>
        {
            ArmTargetGuard.VerifyTargetMatchesSelectedEmulatorOrThrow(publicOptions, expectedFloci, "Floci Azure");
            return Task.CompletedTask;
        });

        // Wrong local port must be rejected.
        var wrongPortOptions = new ArmClientOptions { Environment = new ArmEnvironment(new Uri("https://127.0.0.1:49999"), "https://127.0.0.1") };
        await Assert.ThrowsAsync<DistributedApplicationException>(() =>
        {
            ArmTargetGuard.VerifyTargetMatchesSelectedEmulatorOrThrow(wrongPortOptions, expectedFloci, "Floci Azure");
            return Task.CompletedTask;
        });

        // Non-HTTPS endpoint must be rejected.
        var httpOptions = new ArmClientOptions { Environment = new ArmEnvironment(new Uri("http://127.0.0.1:45123"), "http://127.0.0.1") };
        await Assert.ThrowsAsync<DistributedApplicationException>(() =>
        {
            ArmTargetGuard.VerifyTargetMatchesSelectedEmulatorOrThrow(httpOptions, expectedFloci, "Floci Azure");
            return Task.CompletedTask;
        });

        // Matching local HTTPS targets pass for both backends.
        var flociOptions = new ArmClientOptions { Environment = new ArmEnvironment(expectedFloci, "https://127.0.0.1") };
        ArmTargetGuard.VerifyTargetMatchesSelectedEmulatorOrThrow(flociOptions, expectedFloci, "Floci Azure");

        var lsOptions = new ArmClientOptions { Environment = new ArmEnvironment(expectedLocalStack, "https://azure.localhost.localstack.cloud") };
        ArmTargetGuard.VerifyTargetMatchesSelectedEmulatorOrThrow(lsOptions, expectedLocalStack, "LocalStack Azure");
    }

    [Test]
    public async Task FormatSanitizedCause_Reports_The_Package_Arm_Target_Rejection()
    {
        var expectedEndpoint = new Uri("https://127.0.0.1:45123");
        var options = new ArmClientOptions
        {
            Environment = new ArmEnvironment(new Uri("https://provider-canary.invalid"), "https://provider-canary.invalid"),
        };
        var failure = await Assert.ThrowsAsync<DistributedApplicationException>(() =>
        {
            ArmTargetGuard.VerifyTargetMatchesSelectedEmulatorOrThrow(options, expectedEndpoint, "Floci Azure");
            return Task.CompletedTask;
        });

        var cause = AzureProvisioningObserver.FormatSanitizedCause(new InvalidOperationException("Unable to provision.", failure));

        await Assert.That(cause).IsEqualTo(
            "Floci Azure stopped provisioning because the resolved ARM target does not match the selected local emulator 'https://127.0.0.1:45123'");
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task FormatSanitizedCause_Reports_Seam_Drift_Without_Exception_Text(bool typeDrift)
    {
        Exception drift = typeDrift
            ? new TypeLoadException("provider-type-canary")
            : new MissingFieldException("provider-field-canary");

        var cause = AzureProvisioningObserver.FormatSanitizedCause(new InvalidOperationException("Unable to provision.", drift));

        await Assert.That(cause).IsEqualTo("Aspire ARM client seam '_options' is not usable; provisioning stopped");
    }

    [Test]
    [Arguments(typeof(DllNotFoundException))]
    [Arguments(typeof(EntryPointNotFoundException))]
    [Arguments(typeof(MissingMethodException))]
    public async Task FormatSanitizedCause_Does_Not_Report_Unrelated_Load_Failures_As_Seam_Drift(Type failureType)
    {
        var failure = (Exception)Activator.CreateInstance(failureType, "provider-load-canary")!;

        var cause = AzureProvisioningObserver.FormatSanitizedCause(new InvalidOperationException("Unable to provision.", failure));

        await Assert.That(cause).IsEqualTo("InvalidOperationException");
    }

    [Test]
    public async Task LocalDeploymentState_Isolates_Azure_Sections_In_Memory_And_Delegates_Parameters()
    {
        var inner = new RecordingDeploymentStateManager();
        var state = new LocalDeploymentState(inner);

        var azureSection = await state.AcquireSectionAsync("Azure");
        azureSection.Data["ResourceGroup"] = "rg-local";
        await state.SaveSectionAsync(azureSection);

        var deploySection = await state.AcquireSectionAsync("Azure:Deployments:storage");
        deploySection.Data["Checksum"] = "abc123";
        await state.SaveSectionAsync(deploySection);

        var paramSection = await state.AcquireSectionAsync("Parameters:db-password");
        paramSection.Data["Value"] = "persisted-param";
        await state.SaveSectionAsync(paramSection);

        // Inner manager must never see Azure or Azure:Deployments:* reads or writes.
        await Assert.That(inner.RecordedOperations)
            .IsEquivalentTo(["read:Parameters:db-password", "write:Parameters:db-password"], CollectionOrdering.Matching);

        // Re-reading Azure section returns cloned in-memory data with incremented version.
        var azureReload = await state.AcquireSectionAsync("Azure");
        await Assert.That(azureReload.Version).IsEqualTo(1);
        await Assert.That(azureReload.Data["ResourceGroup"]?.GetValue<string>()).IsEqualTo("rg-local");

        // Stale version fails optimistic concurrency check.
        var staleSection = new DeploymentStateSection("Azure", new JsonObject { ["ResourceGroup"] = "stale" }, version: 0);
        await Assert.ThrowsAsync<InvalidOperationException>(() => state.SaveSectionAsync(staleSection));

        // ClearAllStateAsync refuses to wipe persisted non-Azure sections.
        await Assert.ThrowsAsync<NotSupportedException>(() => state.ClearAllStateAsync());
    }

    [Test]
    [Arguments("floci")]
    [Arguments("localstack")]
    public async Task Enabled_Backend_Wires_InMemory_State_And_Synthetic_Credential_Regardless_Of_Declaration_Order(string backendKind)
    {
        var builder = AzureTestApplicationBuilder.CreateRunBuilder();
        // Declare Azure Storage BEFORE emulator to verify declaration-order independence.
        builder.AddAzureStorage("storage-first");

        if (backendKind == "floci")
        {
            builder.AddFlociForAzure("floci-az");
        }
        else
        {
            builder.AddLocalStackForAzure("ls-az");
        }

        await using var app = builder.Build();
        var credentialProvider = app.Services.GetRequiredService<ITokenCredentialProvider>();
        var stateManager = app.Services.GetRequiredService<IDeploymentStateManager>();

        await Assert.That(credentialProvider).IsTypeOf<AzureSyntheticCredentialProvider>();
        await Assert.That(stateManager).IsTypeOf<LocalDeploymentState>();

        var expectedScope = backendKind == "floci"
            ? "https://127.0.0.1/.default"
            : "https://azure.localhost.localstack.cloud/.default";

        var armToken = await credentialProvider.TokenCredential.GetTokenAsync(new TokenRequestContext([expectedScope]), CancellationToken.None);
        var graphToken = await credentialProvider.TokenCredential.GetTokenAsync(
            new TokenRequestContext([AzureSyntheticCredentialProvider.GraphPrincipalScope]), CancellationToken.None);

        await Assert.That(armToken.Token.Split('.').Length).IsEqualTo(3);
        await Assert.That(graphToken.Token).IsEqualTo(armToken.Token);

        // Decode payload and verify GUID oid + idtyp=app.
        var payloadPart = graphToken.Token.Split('.')[1].Replace('-', '+').Replace('_', '/');
        payloadPart = payloadPart.PadRight(payloadPart.Length + ((4 - (payloadPart.Length % 4)) % 4), '=');
        using var payloadDoc = JsonDocument.Parse(Convert.FromBase64String(payloadPart));
        await Assert.That(Guid.TryParse(payloadDoc.RootElement.GetProperty("oid").GetString(), out _)).IsTrue();
        await Assert.That(payloadDoc.RootElement.GetProperty("idtyp").GetString()).IsEqualTo("app");

        // Public ARM scope must be rejected fail-closed.
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await credentialProvider.TokenCredential.GetTokenAsync(
                new TokenRequestContext(["https://management.azure.com/.default"]), CancellationToken.None));
    }

    [Test]
    public async Task Current_Provisioning_Task_Identity_Is_Distinct_From_Earlier_Completed_Task()
    {
        var builder = AzureTestApplicationBuilder.CreateRunBuilder();
        var storage = builder.AddAzureStorage("storage");
        var blobs = storage.AddBlobs("blobs");
        builder.AddFlociForAzure("floci-az");

        // Simulate a stale completed task and a stale output before provisioning assigns the current task.
        var earlierTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        earlierTcs.TrySetResult();
        storage.Resource.Outputs["blobEndpoint"] = "https://stale-before-start.invalid/";
        storage.Resource.ProvisioningTaskCompletionSource = earlierTcs;

        // Replace completed TCS with a fresh incomplete current TCS (matching AzureProvisioningController.cs:1096-1099).
        var currentTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        storage.Resource.ProvisioningTaskCompletionSource = currentTcs;

        await Assert.That(ReferenceEquals(earlierTcs, currentTcs)).IsFalse();
        await Assert.That(ReferenceEquals(earlierTcs.Task, currentTcs.Task)).IsFalse();
        await Assert.That(earlierTcs.Task.IsCompletedSuccessfully).IsTrue();
        await Assert.That(currentTcs.Task.IsCompleted).IsFalse();

        // A consumer reading the unmodified typed Blob reference must wait on currentTcs, not earlierTcs.
        var resolveTask = blobs.Resource.ConnectionStringExpression.GetValueAsync(CancellationToken.None).AsTask();
        await Assert.That(resolveTask.IsCompleted).IsFalse();

        storage.Resource.Outputs["blobEndpoint"] = "https://127.0.0.1:41234/flocistorage01";
        currentTcs.TrySetResult();

        var resolvedUri = await resolveTask;
        await Assert.That(resolvedUri).IsEqualTo("https://127.0.0.1:41234/flocistorage01");
    }

    [Test]
    [NotInParallel(TestLocks.ProcessExitCode)]
    public async Task Rejected_Deployment_Sanitizes_Canaries_Stops_Host_And_Preserves_Earlier_Outputs()
    {
        var previousExitCode = Environment.ExitCode;
        try
        {
            Environment.ExitCode = 0;

            var builder = AzureTestApplicationBuilder.CreateRunBuilder();
            var floci = builder.AddFlociForAzure("floci-az");
            var storage1 = builder.AddAzureStorage("storage-one");
            var storage2 = builder.AddAzureStorage("storage-two");

            var capturedLogs = new ConcurrentQueue<(LogLevel Level, string Message)>();
            builder.Services.AddLogging(logging => logging.AddProvider(new CapturingLoggerProvider(capturedLogs)));

            await using var app = builder.Build();
            await AzureTestApplicationBuilder.PublishBeforeStartAsync(app);

            var lifetime = app.Services.GetRequiredService<IHostApplicationLifetime>();
            var stopObserved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            await using var stopReg = lifetime.ApplicationStopping.Register(() => stopObserved.TrySetResult());

            // Earlier resource already succeeded and published outputs.
            var tcs1 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            storage1.Resource.Outputs["blobEndpoint"] = "https://127.0.0.1:41234/storageone";
            storage1.Resource.ProvisioningTaskCompletionSource = tcs1;
            tcs1.TrySetResult();

            var tcs2 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            storage2.Resource.ProvisioningTaskCompletionSource = tcs2;

            var preflight = new AzureBicepCompilerPreflight(_ => null, (_, _) => Task.FromResult(false));
            using var observer = new AzureProvisioningObserver(floci.Resource, preflight);

            await Assert.ThrowsAsync<AzureDeploymentRejectedException>(() =>
                observer.OnBeforeResourceStartedAsync(
                    new BeforeResourceStartedEvent(storage2.Resource, app.Services),
                    CancellationToken.None));

            var canaryException = new RequestFailedException(
                status: 400,
                message: "Deployment failed: CANARY_MSG_SECRET_111 CANARY_BODY_SECRET_222",
                errorCode: "CANARY_CODE_SECRET_333",
                innerException: null);
            tcs2.TrySetException(new InvalidOperationException("Unable to provision storage-two.", canaryException));

            await stopObserved.Task.WaitAsync(TimeSpan.FromSeconds(5));

            await Assert.That(lifetime.ApplicationStopping.IsCancellationRequested).IsTrue();
            await Assert.That(Environment.ExitCode).IsEqualTo(1);
            await Assert.That(storage1.Resource.Outputs["blobEndpoint"]?.ToString()).IsEqualTo("https://127.0.0.1:41234/storageone");
            await Assert.That(storage2.Resource.Outputs).IsEmpty();

            var errorLogs = capturedLogs.Where(static entry => entry.Level == LogLevel.Error).Select(static entry => entry.Message).ToArray();
            await Assert.That(errorLogs).HasSingleItem();
            await Assert.That(errorLogs[0]).Contains("storage-two").And.Contains("Floci Azure").And.Contains("HTTP 400");
            await Assert.That(errorLogs[0]).DoesNotContain("CANARY_CODE_SECRET_333");
            await Assert.That(errorLogs[0]).DoesNotContain("CANARY_MSG_SECRET_111");
            await Assert.That(errorLogs[0]).DoesNotContain("CANARY_BODY_SECRET_222");
        }
        finally
        {
            Environment.ExitCode = previousExitCode;
        }
    }

    [Test]
    public async Task FormatSanitizedCause_Covers_All_Rejection_Categories_And_Cancellation_Does_Not_Reject()
    {
        var missingCompiler = new AzureDeploymentRejectedException("neither standalone 'bicep' nor 'az' was found");
        await Assert.That(AzureProvisioningObserver.FormatSanitizedCause(missingCompiler))
            .Contains("neither standalone 'bicep' nor 'az'");

        var badOutput = new AzureDeploymentRejectedException("Floci Azure rejected unrecognized public host 'evil.example.com'");
        await Assert.That(AzureProvisioningObserver.FormatSanitizedCause(badOutput))
            .Contains("evil.example.com");

        var invalidTemplate = new InvalidOperationException("Failed to compile bicep file: /tmp/secret.bicep\nBCP007");
        await Assert.That(AzureProvisioningObserver.FormatSanitizedCause(invalidTemplate))
            .IsEqualTo("Bicep template compilation failed");

        // Cancellation during pending deployment does not log a rejection error.
        var builder = AzureTestApplicationBuilder.CreateRunBuilder();
        var floci = builder.AddFlociForAzure("floci-az");
        var storage = builder.AddAzureStorage("storage-cancel");

        var capturedLogs = new ConcurrentQueue<(LogLevel Level, string Message)>();
        var cancelObserved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        builder.Services.AddLogging(logging =>
        {
            logging.SetMinimumLevel(LogLevel.Debug);
            logging.AddProvider(new CapturingLoggerProvider(capturedLogs, message =>
            {
                if (message.Contains("cancellation or host shutdown", StringComparison.Ordinal))
                {
                    cancelObserved.TrySetResult();
                }
            }));
        });

        await using var app = builder.Build();
        await AzureTestApplicationBuilder.PublishBeforeStartAsync(app);

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        storage.Resource.ProvisioningTaskCompletionSource = tcs;

        var preflight = new AzureBicepCompilerPreflight(_ => null, (_, _) => Task.FromResult(false));
        using var observer = new AzureProvisioningObserver(floci.Resource, preflight);
        await Assert.ThrowsAsync<AzureDeploymentRejectedException>(() =>
            observer.OnBeforeResourceStartedAsync(
                new BeforeResourceStartedEvent(storage.Resource, app.Services),
                CancellationToken.None));

        var lifetime = app.Services.GetRequiredService<IHostApplicationLifetime>();
        lifetime.StopApplication();
        await cancelObserved.Task.WaitAsync(TimeSpan.FromSeconds(5));

        await Assert.That(storage.Resource.Outputs).IsEmpty();
        await Assert.That(capturedLogs.Where(static entry => entry.Level == LogLevel.Error)).IsEmpty();
    }

    [Test]
    public async Task AddFlociForAzure_Automatically_Isolates_Adopted_Storage_Child_HealthChecks_Preserving_Azurite_And_User_Checks()
    {
        var builder = AzureTestApplicationBuilder.CreateRunBuilder();
        var userCheckCalls = 0;
        builder.Services.AddHealthChecks().AddCheck("neighbor-user-check", () =>
        {
            Interlocked.Increment(ref userCheckCalls);
            return HealthCheckResult.Healthy("neighbor-ok");
        });

        var adoptedStorage = builder.AddAzureStorage("adopted-storage");
        var adoptedBlobs = adoptedStorage.AddBlobs("adopted-blobs");
        var adoptedQueues = adoptedStorage.AddQueues("adopted-queues");
        var azuriteStorage = builder.AddAzureStorage("azurite-storage").RunAsEmulator();
        var azuriteBlobs = azuriteStorage.AddBlobs("azurite-blobs");
        builder.AddFlociForAzure("floci-az");

        await using var app = builder.Build();
        await AzureTestApplicationBuilder.PublishBeforeStartAsync(app);

        var registrations = app.Services.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value.Registrations;

        // Adopted Storage children are automatically replaced with AdoptedStorageChildHealthCheck (no DefaultAzureCredential).
        var adoptedBlobReg = registrations.Single(reg => string.Equals(reg.Name, $"{adoptedBlobs.Resource.Name}_check", StringComparison.Ordinal));
        var adoptedQueueReg = registrations.Single(reg => string.Equals(reg.Name, $"{adoptedQueues.Resource.Name}_check", StringComparison.Ordinal));
        await Assert.That(adoptedBlobReg.Factory(app.Services)).IsTypeOf<AdoptedStorageChildHealthCheck>();
        await Assert.That(adoptedQueueReg.Factory(app.Services)).IsTypeOf<AdoptedStorageChildHealthCheck>();

        // Running the replaced check before Floci endpoint allocation returns Unhealthy cleanly (no DefaultAzureCredential).
        var healthService = app.Services.GetRequiredService<HealthCheckService>();
        var adoptedReport = await healthService.CheckHealthAsync(
            reg => string.Equals(reg.Name, $"{adoptedBlobs.Resource.Name}_check", StringComparison.Ordinal));
        await Assert.That(adoptedReport.Status).IsEqualTo(HealthStatus.Unhealthy);
        await Assert.That(adoptedReport.Entries[$"{adoptedBlobs.Resource.Name}_check"].Description)
            .Contains("floci-az");

        // Neighbor user check remains untouched and healthy.
        var userReport = await healthService.CheckHealthAsync(
            reg => string.Equals(reg.Name, "neighbor-user-check", StringComparison.Ordinal));
        await Assert.That(userReport.Status).IsEqualTo(HealthStatus.Healthy);
        await Assert.That(userCheckCalls).IsEqualTo(1);

        // Azurite's stock check registration remains untouched (throws uninitialized connection string).
        var azuriteReg = registrations.Single(reg => string.Equals(reg.Name, $"{azuriteBlobs.Resource.Name}_check", StringComparison.Ordinal));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Task.FromResult(azuriteReg.Factory(app.Services)));
    }

    [Test]
    public async Task AddLocalStackForAzure_Isolates_Adopted_Storage_Child_HealthCheck_Without_DefaultAzureCredential_Fallback()
    {
        var builder = AzureTestApplicationBuilder.CreateRunBuilder();
        var adoptedStorage = builder.AddAzureStorage("adopted-storage");
        var adoptedBlobs = adoptedStorage.AddBlobs("adopted-blobs");
        builder.AddLocalStackForAzure("ls-az");

        await using var app = builder.Build();
        await AzureTestApplicationBuilder.PublishBeforeStartAsync(app);

        var registrations = app.Services.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value.Registrations;
        var adoptedBlobReg = registrations.Single(reg => string.Equals(reg.Name, $"{adoptedBlobs.Resource.Name}_check", StringComparison.Ordinal));
        var check = adoptedBlobReg.Factory(app.Services);
        await Assert.That(check).IsTypeOf<AdoptedStorageChildHealthCheck>();

        var result = await check.CheckHealthAsync(new HealthCheckContext());
        await Assert.That(result.Status).IsEqualTo(HealthStatus.Unhealthy);
        await Assert.That(result.Description).Contains("'adopted-blobs' is not provisioned on 'ls-az' yet");
    }

    [Test]
    public async Task PreOrchestrator_Adopts_Generated_RoleAssignment_Child_While_Still_Rejecting_Standalone_Unadopted_Bicep()
    {
        var builder = AzureTestApplicationBuilder.CreateRunBuilder();
        builder.AddFlociForAzure("floci-az");
        var storage = builder.AddAzureStorage("storage");
        await using var app = builder.Build();
        await AzureTestApplicationBuilder.PublishBeforeStartAsync(app);

        var model = app.Services.GetRequiredService<DistributedApplicationModel>();
        var generatedRoles = new AzureRoleAssignmentResource(
            "storage-roles",
            storage.Resource,
            ownerResource: null,
            identityResource: null,
            static _ => { });
        model.Resources.Add(generatedRoles);

        var guard = app.Services.GetRequiredService<AzurePreOrchestratorGuard>();
        await guard.StartAsync(CancellationToken.None);

        await Assert.That(generatedRoles.HasAnnotationOfType<AzureAdoptedResourceAnnotation>()).IsTrue();

        // Adding a standalone unadopted Bicep resource afterwards must still be rejected.
        model.Resources.Add(new AzureBicepResource("rogue-bicep", templateString: "param location string"));
        var error = await Assert.ThrowsAsync<DistributedApplicationException>(() => guard.StartAsync(CancellationToken.None));
        await Assert.That(error!.Message).Contains("'rogue-bicep'").And.DoesNotContain("'storage-roles'");
    }

    private sealed class RecordingDeploymentStateManager : IDeploymentStateManager
    {
        private readonly Dictionary<string, DeploymentStateSection> _store = [with(StringComparer.OrdinalIgnoreCase)];
        public List<string> RecordedOperations { get; } = [];
        public string? StateFilePath => "/tmp/unused-state.json";

        public Task<DeploymentStateSection> AcquireSectionAsync(string sectionName, CancellationToken cancellationToken = default)
        {
            RecordedOperations.Add($"read:{sectionName}");
            _store.TryGetValue(sectionName, out var existing);
            return Task.FromResult(new DeploymentStateSection(sectionName, existing?.Data.DeepClone().AsObject(), existing?.Version ?? 0));
        }

        public Task<DeploymentStateSection> AcquireCurrentSectionAsync(string sectionName, CancellationToken cancellationToken = default) =>
            AcquireSectionAsync(sectionName, cancellationToken);

        public Task SaveSectionAsync(DeploymentStateSection section, CancellationToken cancellationToken = default)
        {
            RecordedOperations.Add($"write:{section.SectionName}");
            section.Version++;
            _store[section.SectionName] = new DeploymentStateSection(section.SectionName, section.Data.DeepClone().AsObject(), section.Version);
            return Task.CompletedTask;
        }

        public Task DeleteSectionAsync(DeploymentStateSection section, CancellationToken cancellationToken = default)
        {
            RecordedOperations.Add($"delete:{section.SectionName}");
            _store.Remove(section.SectionName);
            return Task.CompletedTask;
        }

        public Task ClearAllStateAsync(CancellationToken cancellationToken = default)
        {
            RecordedOperations.Add("clear-all");
            _store.Clear();
            return Task.CompletedTask;
        }
    }

    private sealed class CapturingLoggerProvider(
        ConcurrentQueue<(LogLevel Level, string Message)> sink,
        Action<string>? onMessage = null) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new CapturingLogger(sink, onMessage);
        public void Dispose()
        {
        }
    }

    private sealed class CapturingLogger(
        ConcurrentQueue<(LogLevel Level, string Message)> sink,
        Action<string>? onMessage) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var message = formatter(state, exception);

            if (exception is not null)
            {
                message = $"{message} | EX={exception}";
            }

            sink.Enqueue((logLevel, message));
            onMessage?.Invoke(message);
        }
    }
}
