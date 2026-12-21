using System.Text.Json.Nodes;
using Aspire.Hosting.LocalStack.Floci;
using global::LocalStack.Tools;
using global::LocalStack.Tools.Catalog;

namespace Aspire.Hosting.LocalStack.Unit.Tests.Tooling;

public sealed class CatalogToolTests : IDisposable
{
    private const string PinnedCommit = "906cd0efe967ac5fe632c6d456e256e88bcede0e";
    private const string NextTag = "v1.2.0";
    private const string NextCommit = "1111111111111111111111111111111111111111";

    private readonly DirectoryInfo _workspace = Directory.CreateTempSubdirectory("localstack-catalog-tests-");
    private readonly string _repoRoot = ToolApp.FindRoot();

    public void Dispose() => _workspace.Delete(recursive: true);

    [Test]
    public async Task Offline_Check_Accepts_The_Checked_In_Catalog_And_Generated_Files()
    {
        var exitCode = await CatalogTool.CheckAsync(_repoRoot, CancellationToken.None);

        await Assert.That(exitCode).IsEqualTo(0);
    }

    [Test]
    public async Task Generated_Enum_And_Backend_Maps_Match_The_Pinned_Ledger_Invariants()
    {
        var values = Enum.GetValues<AwsEmulatorService>();
        await Assert.That(values.Length).IsEqualTo(189);
        await Assert.That(values.Cast<int>())
            .IsEquivalentTo(Enumerable.Range(0, 189), TUnit.Assertions.Enums.CollectionOrdering.Matching);

        // Spot-check frozen bootstrap and appended ordinals via runtime enum metadata.
        var ordinalsByName = values.ToDictionary(static v => v.ToString(), static v => (int)v, StringComparer.Ordinal);
        await Assert.That(ordinalsByName[nameof(AwsEmulatorService.ApiGateway)]).IsEqualTo(0);
        await Assert.That(ordinalsByName[nameof(AwsEmulatorService.DynamoDb)]).IsEqualTo(3);
        await Assert.That(ordinalsByName[nameof(AwsEmulatorService.DynamoDbStreams)]).IsEqualTo(4);
        await Assert.That(ordinalsByName[nameof(AwsEmulatorService.S3)]).IsEqualTo(7);
        await Assert.That(ordinalsByName[nameof(AwsEmulatorService.Sqs)]).IsEqualTo(11);
        await Assert.That(ordinalsByName[nameof(AwsEmulatorService.Translate)]).IsEqualTo(188);

        // LGR-8 counts at v1.1.0.
        await Assert.That(FlociServiceCatalog.ExternalKeys.Count).IsEqualTo(155);
        await Assert.That(values.Length - FlociServiceCatalog.ExternalKeys.Count).IsEqualTo(34);
        var hiddenServices = FlociServiceCatalog.ExternalKeys
            .Where(static kvp => kvp.Value.Any(static key => FlociServiceCatalog.HiddenStatusKeys.Contains(key)))
            .Select(static kvp => kvp.Key)
            .OrderBy(static service => (int)service)
            .ToArray();
        await Assert.That(hiddenServices).IsEquivalentTo(
            [AwsEmulatorService.Sts, AwsEmulatorService.Ec2InstanceConnect, AwsEmulatorService.Signin],
            TUnit.Assertions.Enums.CollectionOrdering.Matching);

        var eligibleServices = FlociServiceCatalog.ExternalKeys
            .Where(static kvp => kvp.Value.All(static key => !FlociServiceCatalog.HiddenStatusKeys.Contains(key)))
            .ToArray();
        await Assert.That(eligibleServices.Length).IsEqualTo(152);
        var distinctVisibleKeys = eligibleServices.SelectMany(static kvp => kvp.Value).Distinct(StringComparer.Ordinal).Count();
        await Assert.That(distinctVisibleKeys).IsEqualTo(136);

        // LocalStack current and legacy maps.
        await Assert.That(LocalStackServiceCatalog.Current.Count).IsEqualTo(125);
        await Assert.That(LocalStackServiceCatalog.Legacy.Count).IsEqualTo(36);
        var binding = await ReadCurrentBindingAsync(_repoRoot);
        await Assert.That(LocalStackServiceCatalog.CurrentImageTag).IsEqualTo(binding["imageTag"]!.GetValue<string>());
        await Assert.That(LocalStackServiceCatalog.LegacyVersion).IsEqualTo("4.14.0");
        await Assert.That(FlociServiceCatalog.VendorVersion).IsEqualTo("2.5.0");
    }

    [Test]
    public async Task Update_Peels_Annotated_Tag_And_Accepts_Forward_Compatible_Minor_Schema()
    {
        var root = await CopyCurrentPinAsync();
        var (ledgerBytes, sourcesLockBytes, flociBytes) = await BuildCandidateBundleAsync(
            nextRelease: "1.2.0",
            schemaVersion: "1.1",
            mutateLedger: ledger =>
            {
                ledger["futureOptionalField"] = "ignored-on-minor";
                ledger["vendors"]!["future-vendor"] = new JsonObject
                {
                    ["product"] = "Future",
                    ["sourceKind"] = "registry-source",
                    ["version"] = "1.0.0",
                    ["capturedAt"] = "2026-12-20",
                    ["membershipSource"] = false,
                };
            });

        using var handler = CreateReleaseHandler(
            tag: NextTag,
            commit: NextCommit,
            annotatedTagSha: "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
            ledgerBytes: ledgerBytes,
            sourcesLockBytes: sourcesLockBytes,
            flociBytes: flociBytes);
        using var client = new HttpClient(handler);

        var exitCode = await CatalogTool.UpdateAsync(root, NextTag, client, CancellationToken.None, NextCommit);

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(await CatalogTool.CheckAsync(root, CancellationToken.None)).IsEqualTo(0);
        var lockJson = await File.ReadAllTextAsync(Path.Combine(root, CatalogTool.LockRelativePath));
        await Assert.That(lockJson).Contains("\"tag\": \"v1.2.0\"")
            .And.Contains($"\"commit\": \"{NextCommit}\"")
            .And.Contains("\"schemaVersion\": \"1.1\"");
    }

    [Test]
    public async Task Refuses_Missing_Checksum_And_Leaves_Previous_Pin_Usable()
    {
        var root = await CopyCurrentPinAsync();
        var (ledgerBytes, sourcesLockBytes, flociBytes) = await BuildCandidateBundleAsync("1.2.0");

        using var handler = CreateReleaseHandler(
            tag: NextTag,
            commit: NextCommit,
            ledgerBytes: ledgerBytes,
            sourcesLockBytes: sourcesLockBytes,
            flociBytes: flociBytes,
            sha256SumsOverride: "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa  service-catalog.json\n");
        using var client = new HttpClient(handler);

        var updateError = await Assert.ThrowsAsync<InvalidDataException>(
            () => CatalogTool.UpdateAsync(root, NextTag, client, CancellationToken.None));
        await Assert.That(updateError!.Message).Contains("Missing valid SHA-256 checksum");
        await AssertPreviousPinIntactAsync(root);

        // Also test missing checksum offline in catalog.lock.json.
        var offlineRoot = await CopyCurrentPinAsync();
        var lockPath = Path.Combine(offlineRoot, CatalogTool.LockRelativePath);
        var lockNode = JsonNode.Parse(await File.ReadAllTextAsync(lockPath))!.AsObject();
        lockNode["files"]!.AsObject().Remove("ledger.json");
        await File.WriteAllTextAsync(lockPath, lockNode.ToJsonString());

        var offlineError = await Assert.ThrowsAsync<InvalidDataException>(
            () => CatalogTool.CheckAsync(offlineRoot, CancellationToken.None));
        await Assert.That(offlineError!.Message).Contains("Missing checksum");
    }

    [Test]
    public async Task Refuses_Changed_Bytes_And_Leaves_Previous_Pin_Usable()
    {
        var root = await CopyCurrentPinAsync();
        var (ledgerBytes, sourcesLockBytes, flociBytes) = await BuildCandidateBundleAsync("1.2.0");
        var wrongSha = new string('0', 64);

        using var handler = CreateReleaseHandler(
            tag: NextTag,
            commit: NextCommit,
            ledgerBytes: ledgerBytes,
            sourcesLockBytes: sourcesLockBytes,
            flociBytes: flociBytes,
            sha256SumsOverride: $"{wrongSha}  ledger.json\n");
        using var client = new HttpClient(handler);

        var updateError = await Assert.ThrowsAsync<InvalidDataException>(
            () => CatalogTool.UpdateAsync(root, NextTag, client, CancellationToken.None));
        await Assert.That(updateError!.Message).Contains("does not match release SHA256SUMS");
        await AssertPreviousPinIntactAsync(root);

        // Also test tampered ledger bytes offline.
        var offlineRoot = await CopyCurrentPinAsync();
        var ledgerPath = Path.Combine(offlineRoot, CatalogTool.LedgerRelativePath);
        await File.AppendAllTextAsync(ledgerPath, " ");

        var offlineError = await Assert.ThrowsAsync<InvalidDataException>(
            () => CatalogTool.CheckAsync(offlineRoot, CancellationToken.None));
        await Assert.That(offlineError!.Message).Contains("SHA-256 mismatch");
    }

    [Test]
    public async Task Refuses_Tag_Commit_Mismatch_And_Leaves_Previous_Pin_Usable()
    {
        var root = await CopyCurrentPinAsync();
        var (ledgerBytes, sourcesLockBytes, flociBytes) = await BuildCandidateBundleAsync("1.2.0");

        using var handler = CreateReleaseHandler(
            tag: NextTag,
            commit: NextCommit,
            ledgerBytes: ledgerBytes,
            sourcesLockBytes: sourcesLockBytes,
            flociBytes: flociBytes);
        using var client = new HttpClient(handler);

        var mismatchError = await Assert.ThrowsAsync<InvalidDataException>(
            () => CatalogTool.UpdateAsync(root, NextTag, client, CancellationToken.None, expectedCommit: PinnedCommit));
        await Assert.That(mismatchError!.Message).Contains("Tag/commit mismatch");
        await AssertPreviousPinIntactAsync(root);

        // Also reject release target_commitish disagreeing with the peeled tag commit.
        using var targetMismatchHandler = CreateReleaseHandler(
            tag: NextTag,
            commit: NextCommit,
            ledgerBytes: ledgerBytes,
            sourcesLockBytes: sourcesLockBytes,
            flociBytes: flociBytes,
            releaseTargetCommitish: PinnedCommit);
        using var targetClient = new HttpClient(targetMismatchHandler);

        var targetError = await Assert.ThrowsAsync<InvalidDataException>(
            () => CatalogTool.UpdateAsync(root, NextTag, targetClient, CancellationToken.None));
        await Assert.That(targetError!.Message).Contains("Tag/commit mismatch");
        await AssertPreviousPinIntactAsync(root);
    }

    [Test]
    [Arguments("2.0", "Unsupported ledger schemaVersion")]
    [Arguments("1.0", "Unknown closed enum value")]
    public async Task Refuses_Wrong_Schema_Or_Unknown_Closed_Enum_And_Leaves_Previous_Pin_Usable(string schemaVersion, string expectedFragment)
    {
        var root = await CopyCurrentPinAsync();
        var (ledgerBytes, sourcesLockBytes, flociBytes) = await BuildCandidateBundleAsync(
            nextRelease: "1.2.0",
            schemaVersion: schemaVersion,
            mutateLedger: schemaVersion == "1.0"
                ? ledger => ledger["services"]!.AsArray()[0]!["lifecycle"]!["state"] = "deprecated"
                : null);

        using var handler = CreateReleaseHandler(
            tag: NextTag,
            commit: NextCommit,
            ledgerBytes: ledgerBytes,
            sourcesLockBytes: sourcesLockBytes,
            flociBytes: flociBytes);
        using var client = new HttpClient(handler);

        var error = await Assert.ThrowsAsync<InvalidDataException>(
            () => CatalogTool.UpdateAsync(root, NextTag, client, CancellationToken.None));
        await Assert.That(error!.Message).Contains(expectedFragment);
        await AssertPreviousPinIntactAsync(root);
    }

    [Test]
    [Arguments("""{"entries":[{"serviceId":"DoesNotExist","reason":"stale","summary":"Custom."}]}""")]
    [Arguments("""{"entries":[{"serviceId":"SQS","reason":"no-op","summary":"AWS service 'SQS'."}]}""")]
    public async Task Refuses_Stale_Override_And_Leaves_Previous_Pin_Usable(string overridesJson)
    {
        var root = await CopyCurrentPinAsync();
        var overridesPath = Path.Combine(root, CatalogTool.OverridesRelativePath);
        await File.WriteAllTextAsync(overridesPath, overridesJson);

        var error = await Assert.ThrowsAsync<InvalidDataException>(
            () => CatalogTool.CheckAsync(root, CancellationToken.None));
        await Assert.That(error!.Message).Contains("Stale override");

        File.Delete(overridesPath);
        await AssertPreviousPinIntactAsync(root);
    }

    [Test]
    public async Task Refuses_Unexpected_Field_In_Lock_Or_Overrides()
    {
        var lockRoot = await CopyCurrentPinAsync();
        var lockPath = Path.Combine(lockRoot, CatalogTool.LockRelativePath);
        var lockNode = JsonNode.Parse(await File.ReadAllTextAsync(lockPath))!.AsObject();
        lockNode["unexpectedField"] = true;
        await File.WriteAllTextAsync(lockPath, lockNode.ToJsonString());

        var lockError = await Assert.ThrowsAsync<InvalidDataException>(
            () => CatalogTool.CheckAsync(lockRoot, CancellationToken.None));
        await Assert.That(lockError!.Message).Contains("Unexpected field 'unexpectedField'");

        var overrideRoot = await CopyCurrentPinAsync();
        var overridesPath = Path.Combine(overrideRoot, CatalogTool.OverridesRelativePath);
        await File.WriteAllTextAsync(overridesPath,
            """{"entries":[{"serviceId":"SQS","reason":"test","summary":"Custom SQS.","ordinal":999}]}""");

        var overrideError = await Assert.ThrowsAsync<InvalidDataException>(
            () => CatalogTool.CheckAsync(overrideRoot, CancellationToken.None));
        await Assert.That(overrideError!.Message).Contains("Unexpected field 'ordinal'");
    }

    [Test]
    public async Task Refuses_Renamed_Member_And_Leaves_Previous_Pin_Usable()
    {
        var root = await CopyCurrentPinAsync();
        var (ledgerBytes, sourcesLockBytes, flociBytes) = await BuildCandidateBundleAsync(
            nextRelease: "1.2.0",
            mutateLedger: ledger =>
            {
                var sqs = ledger["services"]!.AsArray().OfType<JsonObject>()
                    .Single(static item => item["enum"]?["name"]?.GetValue<string>() == "Sqs");
                sqs["enum"]!["name"] = "SimpleQueueService";
            });

        using var handler = CreateReleaseHandler(
            tag: NextTag,
            commit: NextCommit,
            ledgerBytes: ledgerBytes,
            sourcesLockBytes: sourcesLockBytes,
            flociBytes: flociBytes);
        using var client = new HttpClient(handler);

        var error = await Assert.ThrowsAsync<InvalidDataException>(
            () => CatalogTool.UpdateAsync(root, NextTag, client, CancellationToken.None));
        await Assert.That(error!.Message).Contains("renamed member 'Sqs' to 'SimpleQueueService'");
        await AssertPreviousPinIntactAsync(root);
    }

    [Test]
    [Arguments(CatalogCodeGenerator.EnumRelativePath)]
    [Arguments(CatalogCodeGenerator.LocalStackMapRelativePath)]
    [Arguments(CatalogCodeGenerator.FlociMapRelativePath)]
    public async Task Refuses_Edited_Generated_Output(string relativePath)
    {
        var root = await CopyCurrentPinAsync();
        var path = Path.Combine(root, relativePath);
        await File.AppendAllTextAsync(path, "// hand edit\n");

        var error = await Assert.ThrowsAsync<InvalidDataException>(
            () => CatalogTool.CheckAsync(root, CancellationToken.None));
        await Assert.That(error!.Message).Contains(relativePath).And.Contains("differs from fresh offline generation");
    }

    [Test]
    public async Task Refuses_Mismatched_Floci_Snapshot_And_Leaves_Previous_Pin_Usable()
    {
        var root = await CopyCurrentPinAsync();
        var (ledgerBytes, sourcesLockBytes, flociBytes) = await BuildCandidateBundleAsync("1.2.0");
        var tamperedFlociBytes = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(flociBytes) + " ");

        using var handler = CreateReleaseHandler(
            tag: NextTag,
            commit: NextCommit,
            ledgerBytes: ledgerBytes,
            sourcesLockBytes: sourcesLockBytes,
            flociBytes: tamperedFlociBytes);
        using var client = new HttpClient(handler);

        var updateError = await Assert.ThrowsAsync<InvalidDataException>(
            () => CatalogTool.UpdateAsync(root, NextTag, client, CancellationToken.None));
        await Assert.That(updateError!.Message).Contains("Floci snapshot SHA-256 mismatch");
        await AssertPreviousPinIntactAsync(root);

        // Also test offline Floci snapshot tampering.
        var offlineRoot = await CopyCurrentPinAsync();
        await File.AppendAllTextAsync(Path.Combine(offlineRoot, CatalogTool.FlociSnapshotRelativePath), " ");

        var offlineError = await Assert.ThrowsAsync<InvalidDataException>(
            () => CatalogTool.CheckAsync(offlineRoot, CancellationToken.None));
        await Assert.That(offlineError!.Message).Contains("Floci snapshot SHA-256 mismatch");
    }

    [Test]
    public async Task Refuses_LocalStack_Current_Binding_Hash_And_Coverage_Revision_Mismatches()
    {
        var hashRoot = await CopyCurrentPinAsync();
        var hashBinding = await ReadCurrentBindingAsync(hashRoot);
        await File.AppendAllTextAsync(Path.Combine(hashRoot, CaptureRelativePath(hashBinding)), " ");
        var hashError = await Assert.ThrowsAsync<InvalidDataException>(
            () => CatalogTool.CheckAsync(hashRoot, CancellationToken.None));
        await Assert.That(hashError!.Message).Contains("SHA-256 mismatch");

        var revRoot = await CopyCurrentPinAsync();
        var bindingPath = Path.Combine(revRoot, CatalogTool.CurrentBindingRelativePath);
        var bindingNode = JsonNode.Parse(await File.ReadAllTextAsync(bindingPath))!.AsObject();
        bindingNode["coverageRevision"] = "0000000000000000000000000000000000000000";
        await File.WriteAllTextAsync(bindingPath, bindingNode.ToJsonString());
        var revError = await Assert.ThrowsAsync<InvalidDataException>(
            () => CatalogTool.CheckAsync(revRoot, CancellationToken.None));
        await Assert.That(revError!.Message).Contains("coverageRevision");

        var fieldRoot = await CopyCurrentPinAsync();
        var fieldBindingPath = Path.Combine(fieldRoot, CatalogTool.CurrentBindingRelativePath);
        var fieldBindingNode = JsonNode.Parse(await File.ReadAllTextAsync(fieldBindingPath))!.AsObject();
        fieldBindingNode["extra"] = "unexpected";
        await File.WriteAllTextAsync(fieldBindingPath, fieldBindingNode.ToJsonString());
        var fieldError = await Assert.ThrowsAsync<InvalidDataException>(
            () => CatalogTool.CheckAsync(fieldRoot, CancellationToken.None));
        await Assert.That(fieldError!.Message).Contains("Unexpected field 'extra'");
    }

    [Test]
    [Arguments("imageRegistry", "mirror.example")]
    [Arguments("imageName", "localstack/localstack-pro")]
    [Arguments("imageTag", "2026.12.1")]
    public async Task Offline_Check_Rejects_A_Binding_For_A_Different_Current_Image(string field, string changedValue)
    {
        var root = await CopyCurrentPinAsync();
        var bindingPath = Path.Combine(root, CatalogTool.CurrentBindingRelativePath);
        var binding = await ReadCurrentBindingAsync(root);
        binding[field] = changedValue;
        await File.WriteAllTextAsync(bindingPath, binding.ToJsonString());

        var error = await Assert.ThrowsAsync<InvalidDataException>(
            () => CatalogTool.CheckAsync(root, CancellationToken.None));

        var boundImage = $"{binding["imageRegistry"]}/{binding["imageName"]}:{binding["imageTag"]}";
        var current = LocalStackRuntimeCatalog.Production.Current;
        await Assert.That(error!.Message).IsEqualTo(
            $"LocalStack current binding image '{boundImage}' does not match the pinned image '{current.Registry}/{current.Image}:{current.Tag}'. Capture the pinned image and update the binding.");
    }

    [Test]
    public async Task Offline_Check_Rejects_A_Capture_From_Another_LocalStack_Version()
    {
        var root = await CopyCurrentPinAsync();
        var binding = await ReadCurrentBindingAsync(root);
        await WriteCaptureAndUpdateBindingHashAsync(root, """{"version":"2026.10.0","services":{"sqs":"available"}}""");

        var error = await Assert.ThrowsAsync<InvalidDataException>(
            () => CatalogTool.CheckAsync(root, CancellationToken.None));

        await Assert.That(error!.Message).IsEqualTo(
            $"LocalStack current capture '{binding["captureFile"]}' reports version '2026.10.0', but the binding pins image tag '{binding["imageTag"]}'. Capture the pinned image and update the binding.");
    }

    [Test]
    public async Task Offline_Check_Rejects_A_Capture_Without_A_Version()
    {
        var root = await CopyCurrentPinAsync();
        var binding = await ReadCurrentBindingAsync(root);
        var captureBytes = Encoding.UTF8.GetBytes("""{"services":{"sqs":"available"}}""");
        await File.WriteAllBytesAsync(Path.Combine(root, CaptureRelativePath(binding)), captureBytes);
        binding["captureSha256"] = CatalogValidator.ComputeSha256Hex(captureBytes);
        await File.WriteAllTextAsync(Path.Combine(root, CatalogTool.CurrentBindingRelativePath), binding.ToJsonString());

        var error = await Assert.ThrowsAsync<InvalidDataException>(
            () => CatalogTool.CheckAsync(root, CancellationToken.None));

        await Assert.That(error!.Message).Contains("Expected a health capture with a string version");
    }

    [Test]
    public async Task Enforces_Ledger_Current_Health_Capture_Rule_Including_Pinpoint_Exception()
    {
        var unexpectedRoot = await CopyCurrentPinAsync();
        await WriteCaptureAndUpdateBindingHashAsync(unexpectedRoot, """{"services":{"sqs":"available","unknown-svc":"available"}}""");
        var unexpectedError = await Assert.ThrowsAsync<InvalidDataException>(
            () => CatalogTool.CheckAsync(unexpectedRoot, CancellationToken.None));
        await Assert.That(unexpectedError!.Message).Contains("localstack-current health drift: 1 unexpected, 0 missing.");

        var pinpointOnlyRoot = await CopyCurrentPinAsync();
        await WriteCaptureAndUpdateBindingHashAsync(pinpointOnlyRoot, """{"services":{"pinpoint":"available"}}""");
        var pinpointOnlyError = await Assert.ThrowsAsync<InvalidDataException>(
            () => CatalogTool.CheckAsync(pinpointOnlyRoot, CancellationToken.None));
        await Assert.That(pinpointOnlyError!.Message).Contains("must contain at least one coverage key");

        var validPinpointRoot = await CopyCurrentPinAsync();
        await WriteCaptureAndUpdateBindingHashAsync(validPinpointRoot, """{"services":{"sqs":"available","pinpoint":"available"}}""");
        await Assert.That(await CatalogTool.CheckAsync(validPinpointRoot, CancellationToken.None)).IsEqualTo(0);
    }

    private static async Task WriteCaptureAndUpdateBindingHashAsync(string root, string captureJson)
    {
        var binding = await ReadCurrentBindingAsync(root);
        var capturePath = Path.Combine(root, CaptureRelativePath(binding));
        var capture = JsonNode.Parse(captureJson)!.AsObject();
        if (!capture.ContainsKey("version"))
        {
            capture["version"] = binding["imageTag"]!.GetValue<string>();
        }

        var captureBytes = Encoding.UTF8.GetBytes(capture.ToJsonString());
        await File.WriteAllBytesAsync(capturePath, captureBytes);
        var bindingPath = Path.Combine(root, CatalogTool.CurrentBindingRelativePath);
        binding["captureSha256"] = CatalogValidator.ComputeSha256Hex(captureBytes);
        await File.WriteAllTextAsync(bindingPath, binding.ToJsonString());
    }

    private static async Task<JsonObject> ReadCurrentBindingAsync(string root) =>
        JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(root, CatalogTool.CurrentBindingRelativePath)))!.AsObject();

    private static string CaptureRelativePath(JsonObject binding) => "catalog/" + binding["captureFile"]!.GetValue<string>();

    private async Task<string> CopyCurrentPinAsync()
    {
        var dir = Path.Combine(_workspace.FullName, Guid.NewGuid().ToString("N"));
        var binding = await ReadCurrentBindingAsync(_repoRoot);
        string[] files =
        [
            CatalogTool.LockRelativePath,
            CatalogTool.LedgerRelativePath,
            CatalogTool.SourcesLockRelativePath,
            CatalogTool.FlociSnapshotRelativePath,
            CatalogTool.CurrentBindingRelativePath,
            CaptureRelativePath(binding),
            CatalogCodeGenerator.EnumRelativePath,
            CatalogCodeGenerator.LocalStackMapRelativePath,
            CatalogCodeGenerator.FlociMapRelativePath,
        ];

        foreach (var relative in files)
        {
            var destination = Path.Combine(dir, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            var bytes = await File.ReadAllBytesAsync(Path.Combine(_repoRoot, relative));
            await File.WriteAllBytesAsync(destination, bytes);
        }

        return dir;
    }

    private async Task AssertPreviousPinIntactAsync(string root)
    {
        await Assert.That(await CatalogTool.CheckAsync(root, CancellationToken.None)).IsEqualTo(0);
        var actualLock = await File.ReadAllBytesAsync(Path.Combine(root, CatalogTool.LockRelativePath));
        var expectedLock = await File.ReadAllBytesAsync(Path.Combine(_repoRoot, CatalogTool.LockRelativePath));
        await Assert.That(actualLock.SequenceEqual(expectedLock)).IsTrue();
        var actualLedger = await File.ReadAllBytesAsync(Path.Combine(root, CatalogTool.LedgerRelativePath));
        var expectedLedger = await File.ReadAllBytesAsync(Path.Combine(_repoRoot, CatalogTool.LedgerRelativePath));
        await Assert.That(actualLedger.SequenceEqual(expectedLedger)).IsTrue();
    }

    private async Task<(byte[] LedgerBytes, byte[] SourcesLockBytes, byte[] FlociBytes)> BuildCandidateBundleAsync(
        string nextRelease,
        string schemaVersion = "1.0",
        Action<JsonObject>? mutateLedger = null)
    {
        var flociBytes = await File.ReadAllBytesAsync(Path.Combine(_repoRoot, CatalogTool.FlociSnapshotRelativePath));
        var sourcesLockNode = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(_repoRoot, CatalogTool.SourcesLockRelativePath)))!.AsObject();
        sourcesLockNode["ledgerRelease"] = nextRelease;
        var sourcesLockBytes = Encoding.UTF8.GetBytes(sourcesLockNode.ToJsonString());

        var ledgerNode = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(_repoRoot, CatalogTool.LedgerRelativePath)))!.AsObject();
        ledgerNode["schemaVersion"] = schemaVersion;
        ledgerNode["sourcesLockSha256"] = CatalogValidator.ComputeSha256Hex(sourcesLockBytes);
        mutateLedger?.Invoke(ledgerNode);
        var ledgerBytes = Encoding.UTF8.GetBytes(ledgerNode.ToJsonString());

        return (ledgerBytes, sourcesLockBytes, flociBytes);
    }

    private static FakeGitHubHandler CreateReleaseHandler(
        string tag,
        string commit,
        byte[] ledgerBytes,
        byte[] sourcesLockBytes,
        byte[] flociBytes,
        string? annotatedTagSha = null,
        string? sha256SumsOverride = null,
        string releaseTargetCommitish = "master")
    {
        var repo = CatalogValidator.ExpectedRepository;
        var sumsContent = sha256SumsOverride ?? $"{CatalogValidator.ComputeSha256Hex(ledgerBytes)}  ledger.json\n";
        var sumsDownloadUrl = $"https://github.com/{repo}/releases/download/{tag}/SHA256SUMS";
        var responses = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            [$"https://api.github.com/repos/{repo}/git/ref/tags/{tag}"] = Encoding.UTF8.GetBytes(
                annotatedTagSha is null
                    ? $"{{\"object\":{{\"type\":\"commit\",\"sha\":\"{commit}\"}}}}"
                    : $"{{\"object\":{{\"type\":\"tag\",\"sha\":\"{annotatedTagSha}\"}}}}"),
            [$"https://api.github.com/repos/{repo}/releases/tags/{tag}"] = Encoding.UTF8.GetBytes(
                $"{{\"tag_name\":\"{tag}\",\"draft\":false,\"prerelease\":false,\"target_commitish\":\"{releaseTargetCommitish}\",\"assets\":[{{\"name\":\"SHA256SUMS\",\"browser_download_url\":\"{sumsDownloadUrl}\"}}]}}"),
            [sumsDownloadUrl] = Encoding.UTF8.GetBytes(sumsContent),
            [$"https://raw.githubusercontent.com/{repo}/{commit}/ledger.json"] = ledgerBytes,
            [$"https://raw.githubusercontent.com/{repo}/{commit}/sources/sources.lock.json"] = sourcesLockBytes,
            [$"https://raw.githubusercontent.com/{repo}/{commit}/snapshots/floci.json"] = flociBytes,
        };

        if (annotatedTagSha is not null)
        {
            responses[$"https://api.github.com/repos/{repo}/git/tags/{annotatedTagSha}"] =
                Encoding.UTF8.GetBytes($"{{\"object\":{{\"type\":\"commit\",\"sha\":\"{commit}\"}}}}");
        }

        return new FakeGitHubHandler(responses);
    }

    private sealed class FakeGitHubHandler(Dictionary<string, byte[]> responses) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri?.AbsoluteUri ?? string.Empty;
            var response = responses.TryGetValue(url, out var body)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) }
                : new HttpResponseMessage(HttpStatusCode.NotFound);
            return Task.FromResult(response);
        }
    }
}
