using System.IO.Abstractions;
using System.Text.Json.Nodes;
using Aspire.Hosting.LocalStack.Floci;
using LocalStack.Tools;
using LocalStack.Tools.Catalog;
using Testably.Abstractions.Testing;
using TUnit.Assertions.Enums;

namespace Aspire.Hosting.LocalStack.Unit.Tests.Tooling;

public sealed class CatalogToolTests
{
    private const string PinnedCommit = "906cd0efe967ac5fe632c6d456e256e88bcede0e";
    private const string NextTag = "v1.2.0";
    private const string NextCommit = "1111111111111111111111111111111111111111";

    private readonly MockFileSystem _fileSystem = new();
    private readonly IDirectoryInfo _workspace;
    private readonly string _repoRoot = ToolApp.FindRoot();

    public CatalogToolTests() => _workspace = _fileSystem.Directory.CreateTempSubdirectory("localstack-catalog-tests-");

    [Test]
    public async Task Offline_Check_Accepts_The_Checked_In_Catalog_And_Generated_Files()
    {
        var exitCode = await new CatalogTool(ToolApp.FileSystem).CheckAsync(_repoRoot, CancellationToken.None);

        await Assert.That(exitCode).IsEqualTo(0);
    }

    [Test]
    public async Task Generated_Enum_And_Backend_Maps_Match_The_Pinned_Ledger_Invariants()
    {
        var values = Enum.GetValues<AwsEmulatorService>();
        await Assert.That(values.Length).IsEqualTo(189);
        await Assert.That(values.Cast<int>())
            .IsEquivalentTo(Enumerable.Range(0, 189), CollectionOrdering.Matching);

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
            CollectionOrdering.Matching);

        var eligibleServices = FlociServiceCatalog.ExternalKeys
            .Where(static kvp => kvp.Value.All(static key => !FlociServiceCatalog.HiddenStatusKeys.Contains(key)))
            .ToArray();
        await Assert.That(eligibleServices.Length).IsEqualTo(152);
        var distinctVisibleKeys = eligibleServices.SelectMany(static kvp => kvp.Value).Distinct(StringComparer.Ordinal).Count();
        await Assert.That(distinctVisibleKeys).IsEqualTo(136);

        // LocalStack current and legacy maps.
        await Assert.That(LocalStackServiceCatalog.Current.Count).IsEqualTo(125);
        await Assert.That(LocalStackServiceCatalog.Legacy.Count).IsEqualTo(36);
        var binding = await ReadCurrentBindingAsync(ToolApp.FileSystem, _repoRoot);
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

        var exitCode = await new CatalogTool(_fileSystem).UpdateAsync(root, NextTag, client, CancellationToken.None, NextCommit);

        await Assert.That(exitCode).IsEqualTo(0);
        var checkedAfterUpdate = await new CatalogTool(_fileSystem).CheckAsync(root, CancellationToken.None);
        await Assert.That(checkedAfterUpdate).IsEqualTo(0);
        var lockJson = await _fileSystem.File.ReadAllTextAsync(Path.Combine(root, CatalogTool.LockRelativePath));
        await Assert.That(lockJson).Contains("\"tag\": \"v1.2.0\"")
            .And.Contains($"\"commit\": \"{NextCommit}\"")
            .And.Contains("\"schemaVersion\": \"1.1\"");
    }

    [Test]
    public async Task Refuses_Missing_Checksum_And_Leaves_Previous_Pin_Usable()
    {
        var (ledgerBytes, sourcesLockBytes, flociBytes) = await BuildCandidateBundleAsync("1.2.0");

        await AssertUpdateIsRefusedAsync(ledgerBytes, sourcesLockBytes, flociBytes, "Missing valid SHA-256 checksum",
            "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa  service-catalog.json\n");

        // Also test missing checksum offline in catalog.lock.json.
        var offlineRoot = await CopyCurrentPinAsync();
        var lockPath = Path.Combine(offlineRoot, CatalogTool.LockRelativePath);
        var lockText = await _fileSystem.File.ReadAllTextAsync(lockPath);
        var lockNode = JsonNode.Parse(lockText)!.AsObject();
        lockNode["files"]!.AsObject().Remove("ledger.json");
        await _fileSystem.File.WriteAllTextAsync(lockPath, lockNode.ToJsonString());

        var offlineError = await Assert.ThrowsAsync<InvalidDataException>(
            () => new CatalogTool(_fileSystem).CheckAsync(offlineRoot, CancellationToken.None));
        await Assert.That(offlineError!.Message).Contains("ledger.json").And.Contains("missing required");
    }

    [Test]
    public async Task Refuses_Changed_Bytes_And_Leaves_Previous_Pin_Usable()
    {
        var (ledgerBytes, sourcesLockBytes, flociBytes) = await BuildCandidateBundleAsync("1.2.0");
        await AssertUpdateIsRefusedAsync(ledgerBytes, sourcesLockBytes, flociBytes, "does not match release SHA256SUMS", $"{new string('0', 64)}  ledger.json\n");

        // Also test tampered ledger bytes offline.
        var offlineRoot = await CopyCurrentPinAsync();
        var ledgerPath = Path.Combine(offlineRoot, CatalogTool.LedgerRelativePath);
        await _fileSystem.File.AppendAllTextAsync(ledgerPath, " ");

        var offlineError = await Assert.ThrowsAsync<InvalidDataException>(
            () => new CatalogTool(_fileSystem).CheckAsync(offlineRoot, CancellationToken.None));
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
            () => new CatalogTool(_fileSystem).UpdateAsync(root, NextTag, client, CancellationToken.None, expectedCommit: PinnedCommit));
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
            () => new CatalogTool(_fileSystem).UpdateAsync(root, NextTag, targetClient, CancellationToken.None));
        await Assert.That(targetError!.Message).Contains("Tag/commit mismatch");
        await AssertPreviousPinIntactAsync(root);
    }

    [Test]
    public async Task Refuses_Another_Major_Schema_And_Leaves_Previous_Pin_Usable()
    {
        var (ledgerBytes, sourcesLockBytes, flociBytes) = await BuildCandidateBundleAsync(nextRelease: "1.2.0", schemaVersion: "2.0");
        await AssertUpdateIsRefusedAsync(ledgerBytes, sourcesLockBytes, flociBytes, "Unsupported ledger schemaVersion");
    }

    [Test]
    public async Task Refuses_Unexpected_Field_In_The_Lock()
    {
        var lockRoot = await CopyCurrentPinAsync();
        var lockPath = Path.Combine(lockRoot, CatalogTool.LockRelativePath);
        var lockText = await _fileSystem.File.ReadAllTextAsync(lockPath);
        var lockNode = JsonNode.Parse(lockText)!.AsObject();
        lockNode["unexpectedField"] = true;
        await _fileSystem.File.WriteAllTextAsync(lockPath, lockNode.ToJsonString());

        var lockError = await Assert.ThrowsAsync<InvalidDataException>(
            () => new CatalogTool(_fileSystem).CheckAsync(lockRoot, CancellationToken.None));
        await Assert.That(lockError!.Message).Contains("'unexpectedField' could not be mapped");
    }

    [Test]
    public async Task Refuses_Renamed_Member_And_Leaves_Previous_Pin_Usable()
    {
        var (ledgerBytes, sourcesLockBytes, flociBytes) = await BuildCandidateBundleAsync(
            nextRelease: "1.2.0",
            mutateLedger: ledger =>
            {
                var sqs = ledger["services"]!.AsArray().OfType<JsonObject>()
                    .Single(static item => item["enum"]?["name"]?.GetValue<string>() == "Sqs");
                sqs["enum"]!["name"] = "SimpleQueueService";
            });

        await AssertUpdateIsRefusedAsync(ledgerBytes, sourcesLockBytes, flociBytes, "from 'Sqs = 11' to 'SimpleQueueService = 11'");
    }

    [Test]
    [Arguments(CatalogCodeGenerator.EnumRelativePath)]
    [Arguments(CatalogCodeGenerator.LocalStackMapRelativePath)]
    [Arguments(CatalogCodeGenerator.FlociMapRelativePath)]
    public async Task Refuses_Edited_Generated_Output(string relativePath)
    {
        var root = await CopyCurrentPinAsync();
        var path = Path.Combine(root, relativePath);
        await _fileSystem.File.AppendAllTextAsync(path, "// hand edit\n");

        var error = await Assert.ThrowsAsync<InvalidDataException>(
            () => new CatalogTool(_fileSystem).CheckAsync(root, CancellationToken.None));
        await Assert.That(error!.Message).Contains(relativePath).And.Contains("differs from fresh offline generation");
    }

    [Test]
    public async Task Refuses_Mismatched_Floci_Snapshot_And_Leaves_Previous_Pin_Usable()
    {
        var (ledgerBytes, sourcesLockBytes, flociBytes) = await BuildCandidateBundleAsync("1.2.0");
        var tamperedFlociBytes = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(flociBytes) + " ");

        await AssertUpdateIsRefusedAsync(ledgerBytes, sourcesLockBytes, tamperedFlociBytes, "snapshots/floci.json SHA-256 mismatch");

        // Also test offline Floci snapshot tampering.
        var offlineRoot = await CopyCurrentPinAsync();
        await _fileSystem.File.AppendAllTextAsync(Path.Combine(offlineRoot, CatalogTool.FlociSnapshotRelativePath), " ");

        var offlineError = await Assert.ThrowsAsync<InvalidDataException>(
            () => new CatalogTool(_fileSystem).CheckAsync(offlineRoot, CancellationToken.None));
        await Assert.That(offlineError!.Message).Contains("snapshots/floci.json SHA-256 mismatch");
    }

    [Test]
    public async Task Refuses_LocalStack_Current_Binding_Hash_And_Coverage_Revision_Mismatches()
    {
        var hashRoot = await CopyCurrentPinAsync();
        var hashBinding = await ReadCurrentBindingAsync(_fileSystem, hashRoot);
        await _fileSystem.File.AppendAllTextAsync(Path.Combine(hashRoot, CaptureRelativePath(hashBinding)), " ");
        var hashError = await Assert.ThrowsAsync<InvalidDataException>(
            () => new CatalogTool(_fileSystem).CheckAsync(hashRoot, CancellationToken.None));
        await Assert.That(hashError!.Message).Contains("SHA-256 mismatch");

        var revRoot = await CopyCurrentPinAsync();
        var bindingPath = Path.Combine(revRoot, CatalogTool.CurrentBindingRelativePath);
        var binding = await _fileSystem.File.ReadAllTextAsync(bindingPath);
        var bindingNode = JsonNode.Parse(binding)!.AsObject();
        bindingNode["coverageRevision"] = "0000000000000000000000000000000000000000";
        await _fileSystem.File.WriteAllTextAsync(bindingPath, bindingNode.ToJsonString());
        var revError = await Assert.ThrowsAsync<InvalidDataException>(
            () => new CatalogTool(_fileSystem).CheckAsync(revRoot, CancellationToken.None));
        await Assert.That(revError!.Message).Contains("coverageRevision");

        var fieldRoot = await CopyCurrentPinAsync();
        var fieldBindingPath = Path.Combine(fieldRoot, CatalogTool.CurrentBindingRelativePath);
        var fieldBinding = await _fileSystem.File.ReadAllTextAsync(fieldBindingPath);
        var fieldBindingNode = JsonNode.Parse(fieldBinding)!.AsObject();
        fieldBindingNode["extra"] = "unexpected";
        await _fileSystem.File.WriteAllTextAsync(fieldBindingPath, fieldBindingNode.ToJsonString());
        var fieldError = await Assert.ThrowsAsync<InvalidDataException>(
            () => new CatalogTool(_fileSystem).CheckAsync(fieldRoot, CancellationToken.None));
        await Assert.That(fieldError!.Message).Contains("'extra' could not be mapped");
    }

    [Test]
    [Arguments("imageRegistry", "mirror.example")]
    [Arguments("imageName", "localstack/localstack-pro")]
    [Arguments("imageTag", "2026.12.1")]
    public async Task Offline_Check_Rejects_A_Binding_For_A_Different_Current_Image(string field, string changedValue)
    {
        var root = await CopyCurrentPinAsync();
        var bindingPath = Path.Combine(root, CatalogTool.CurrentBindingRelativePath);
        var binding = await ReadCurrentBindingAsync(_fileSystem, root);
        binding[field] = changedValue;
        await _fileSystem.File.WriteAllTextAsync(bindingPath, binding.ToJsonString());

        var error = await Assert.ThrowsAsync<InvalidDataException>(
            () => new CatalogTool(_fileSystem).CheckAsync(root, CancellationToken.None));

        var boundImage = $"{binding["imageRegistry"]}/{binding["imageName"]}:{binding["imageTag"]}";
        var current = LocalStackRuntimeCatalog.Production.Current;
        await Assert.That(error!.Message).IsEqualTo(
            $"LocalStack current binding image '{boundImage}' does not match the pinned image '{current.Registry}/{current.Image}:{current.Tag}'. Capture the pinned image and update the binding.");
    }

    [Test]
    public async Task Offline_Check_Rejects_A_Capture_From_Another_LocalStack_Version()
    {
        var root = await CopyCurrentPinAsync();
        var binding = await ReadCurrentBindingAsync(_fileSystem, root);
        await WriteCaptureAndUpdateBindingHashAsync(root, """{"version":"2026.10.0","services":{"sqs":"available"}}""");

        var error = await Assert.ThrowsAsync<InvalidDataException>(
            () => new CatalogTool(_fileSystem).CheckAsync(root, CancellationToken.None));

        await Assert.That(error!.Message).IsEqualTo(
            $"LocalStack current capture '{binding["captureFile"]}' reports version '2026.10.0', but the binding pins image tag '{binding["imageTag"]}'. Capture the pinned image and update the binding.");
    }

    [Test]
    public async Task Offline_Check_Rejects_A_Capture_Without_A_Version()
    {
        var root = await CopyCurrentPinAsync();
        var binding = await ReadCurrentBindingAsync(_fileSystem, root);
        var captureBytes = Encoding.UTF8.GetBytes("""{"services":{"sqs":"available"}}""");
        await _fileSystem.File.WriteAllBytesAsync(Path.Combine(root, CaptureRelativePath(binding)), captureBytes);
        binding["captureSha256"] = CatalogValidator.ComputeSha256Hex(captureBytes);
        await _fileSystem.File.WriteAllTextAsync(Path.Combine(root, CatalogTool.CurrentBindingRelativePath), binding.ToJsonString());

        var error = await Assert.ThrowsAsync<InvalidDataException>(
            () => new CatalogTool(_fileSystem).CheckAsync(root, CancellationToken.None));

        await Assert.That(error!.Message).Contains("missing required properties");
    }

    [Test]
    public async Task Enforces_Ledger_Current_Health_Capture_Rule_And_Passes_Over_Other_Clouds()
    {
        var unexpectedRoot = await CopyCurrentPinAsync();
        await WriteCaptureAndUpdateBindingHashAsync(unexpectedRoot, """{"services":{"sqs":"available","unknown-svc":"available"}}""");
        var unexpectedError = await Assert.ThrowsAsync<InvalidDataException>(
            () => new CatalogTool(_fileSystem).CheckAsync(unexpectedRoot, CancellationToken.None));
        await Assert.That(unexpectedError!.Message).Contains("localstack-current health drift: 1 unexpected of 2 keys.");

        var pinpointOnlyRoot = await CopyCurrentPinAsync();
        await WriteCaptureAndUpdateBindingHashAsync(pinpointOnlyRoot, """{"services":{"pinpoint":"available"}}""");
        var pinpointOnlyError = await Assert.ThrowsAsync<InvalidDataException>(
            () => new CatalogTool(_fileSystem).CheckAsync(pinpointOnlyRoot, CancellationToken.None));
        await Assert.That(pinpointOnlyError!.Message).Contains("health drift: 0 unexpected of 0 keys.");

        var validRoot = await CopyCurrentPinAsync();
        await WriteCaptureAndUpdateBindingHashAsync(validRoot,
            """{"services":{"sqs":"available","pinpoint":"available","Microsoft.Storage":"available","gcp-something":"available","slack-app-emulator":"available"}}""");
        var exitCode = await new CatalogTool(_fileSystem).CheckAsync(validRoot, CancellationToken.None);
        await Assert.That(exitCode).IsEqualTo(0);
    }

    private async Task WriteCaptureAndUpdateBindingHashAsync(string root, string captureJson)
    {
        var binding = await ReadCurrentBindingAsync(_fileSystem, root);
        var capturePath = Path.Combine(root, CaptureRelativePath(binding));
        var capture = JsonNode.Parse(captureJson)!.AsObject();

        if (!capture.ContainsKey("version"))
        {
            capture["version"] = binding["imageTag"]!.GetValue<string>();
        }

        var captureBytes = Encoding.UTF8.GetBytes(capture.ToJsonString());
        await _fileSystem.File.WriteAllBytesAsync(capturePath, captureBytes);
        var bindingPath = Path.Combine(root, CatalogTool.CurrentBindingRelativePath);
        binding["captureSha256"] = CatalogValidator.ComputeSha256Hex(captureBytes);
        await _fileSystem.File.WriteAllTextAsync(bindingPath, binding.ToJsonString());
    }

    private static async Task<JsonObject> ReadCurrentBindingAsync(IFileSystem fileSystem, string root)
    {
        var text = await fileSystem.File.ReadAllTextAsync(Path.Combine(root, CatalogTool.CurrentBindingRelativePath));
        return JsonNode.Parse(text)!.AsObject();
    }

    private static string CaptureRelativePath(JsonObject binding) => "catalog/" + binding["captureFile"]!.GetValue<string>();

    private async Task<string> CopyCurrentPinAsync()
    {
        var dir = Path.Combine(_workspace.FullName, Guid.NewGuid().ToString("N"));
        var binding = await ReadCurrentBindingAsync(ToolApp.FileSystem, _repoRoot);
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
            _fileSystem.Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            var bytes = await ToolApp.FileSystem.File.ReadAllBytesAsync(Path.Combine(_repoRoot, relative));
            await _fileSystem.File.WriteAllBytesAsync(destination, bytes);
        }

        return dir;
    }

    private async Task AssertUpdateIsRefusedAsync(byte[] ledgerBytes, byte[] sourcesLockBytes, byte[] flociBytes, string expectedFragment, string? sha256Sums = null)
    {
        var root = await CopyCurrentPinAsync();
        using var handler = CreateReleaseHandler(NextTag, NextCommit, ledgerBytes, sourcesLockBytes, flociBytes, sha256SumsOverride: sha256Sums);
        using var client = new HttpClient(handler);

        var error = await Assert.ThrowsAsync<InvalidDataException>(() => new CatalogTool(_fileSystem).UpdateAsync(root, NextTag, client, CancellationToken.None));
        await Assert.That(error!.Message).Contains(expectedFragment);
        await AssertPreviousPinIntactAsync(root);
    }

    private async Task AssertPreviousPinIntactAsync(string root)
    {
        var exitCode = await new CatalogTool(_fileSystem).CheckAsync(root, CancellationToken.None);
        await Assert.That(exitCode).IsEqualTo(0);
        var actualLock = await _fileSystem.File.ReadAllBytesAsync(Path.Combine(root, CatalogTool.LockRelativePath));
        var expectedLock = await ToolApp.FileSystem.File.ReadAllBytesAsync(Path.Combine(_repoRoot, CatalogTool.LockRelativePath));
        await Assert.That(actualLock.SequenceEqual(expectedLock)).IsTrue();
        var actualLedger = await _fileSystem.File.ReadAllBytesAsync(Path.Combine(root, CatalogTool.LedgerRelativePath));
        var expectedLedger = await ToolApp.FileSystem.File.ReadAllBytesAsync(Path.Combine(_repoRoot, CatalogTool.LedgerRelativePath));
        await Assert.That(actualLedger.SequenceEqual(expectedLedger)).IsTrue();
    }

    private async Task<CandidateBundle> BuildCandidateBundleAsync(
        string nextRelease,
        string schemaVersion = "1.0",
        Action<JsonObject>? mutateLedger = null)
    {
        var flociBytes = await ToolApp.FileSystem.File.ReadAllBytesAsync(Path.Combine(_repoRoot, CatalogTool.FlociSnapshotRelativePath));
        var sourcesLock = await ToolApp.FileSystem.File.ReadAllTextAsync(Path.Combine(_repoRoot, CatalogTool.SourcesLockRelativePath));
        var sourcesLockNode = JsonNode.Parse(sourcesLock)!.AsObject();
        sourcesLockNode["ledgerRelease"] = nextRelease;
        var sourcesLockBytes = Encoding.UTF8.GetBytes(sourcesLockNode.ToJsonString());

        var ledger = await ToolApp.FileSystem.File.ReadAllTextAsync(Path.Combine(_repoRoot, CatalogTool.LedgerRelativePath));
        var ledgerNode = JsonNode.Parse(ledger)!.AsObject();
        ledgerNode["schemaVersion"] = schemaVersion;
        ledgerNode["sourcesLockSha256"] = CatalogValidator.ComputeSha256Hex(sourcesLockBytes);
        mutateLedger?.Invoke(ledgerNode);
        var ledgerBytes = Encoding.UTF8.GetBytes(ledgerNode.ToJsonString());

        return new CandidateBundle(ledgerBytes, sourcesLockBytes, flociBytes);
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

    private sealed record CandidateBundle(byte[] LedgerBytes, byte[] SourcesLockBytes, byte[] FlociBytes);
}
