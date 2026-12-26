using System.Collections.Concurrent;
using Aspire.Hosting.LocalStack.LocalStack;
using Aspire.Hosting.LocalStack.Shared;

namespace Aspire.Hosting.LocalStack.Integration.Tests.TestInfrastructure;

internal enum RuntimeTestProfile
{
    Current,
    Legacy,
}

internal sealed class RuntimeTestConfiguration
{
    private static readonly Lazy<RuntimeTestConfiguration> ProcessConfiguration = new(() => Read(
        Environment.GetEnvironmentVariable("LOCALSTACK_TEST_RUNTIME"),
        LocalStackRuntimeCatalog.Production,
        Environment.GetEnvironmentVariable("LOCALSTACK_TEST_RESULTS_DIRECTORY"),
        executionId: Environment.GetEnvironmentVariable("LOCALSTACK_TEST_EXECUTION_ID")));

    private readonly ConcurrentDictionary<string, byte> _recordedGroups = new(StringComparer.Ordinal);

    private RuntimeTestConfiguration(RuntimeTestProfile profile, LocalStackRuntimeImage expectedImage, string outputDirectory, string? executionId)
    {
        Profile = profile;
        ExpectedImage = expectedImage;
        OutputDirectory = outputDirectory;
        ExecutionId = executionId;
    }

    internal RuntimeTestProfile Profile { get; }

    internal LocalStackRuntimeImage ExpectedImage { get; }

    internal string OutputDirectory { get; }

    internal string? ExecutionId { get; }

    internal static Task<RuntimeTestConfiguration> ForCurrentProcessAsync(CancellationToken cancellationToken = default)
        => Task.FromResult(ProcessConfiguration.Value).WaitAsync(cancellationToken);

    internal IResourceBuilder<LocalStackResource> ConfigureContainer(IResourceBuilder<LocalStackResource> builder) =>
        Profile == RuntimeTestProfile.Legacy ? builder.WithLegacyRuntime() : builder;

    /// <summary>
    /// Adds the emulator of a shared scenario that names the resource and sets the region and session token itself.
    /// Both backends get the same identity.
    /// </summary>
    internal IResourceBuilder<ContainerResource> AddEmulator(IDistributedApplicationBuilder builder, string emulatorName,
        string resourceName, string region, string? sessionToken = null) =>
        string.Equals(emulatorName, ProbeScenario.FlociName, StringComparison.Ordinal)
            ? builder.AddFlociForAws(resourceName,
                options => options.WithRegion(region).WithCredentials("test", "test", sessionToken))
            : ConfigureContainer(builder.AddLocalStack(resourceName,
                options => options.WithEnabled(true).WithRegion(region).WithCredentials("test", "test", sessionToken)));

    internal string[] CreateAppHostArguments() =>
    [
        "Aspire:Hosting:LocalStack:Enabled=true",
        Profile == RuntimeTestProfile.Legacy
            ? "Playground:LocalStack:UseLegacy=true"
            : "Playground:LocalStack:UseLegacy=false",
    ];

    /// <summary>The arguments of a sample AppHost that lets one setting choose its emulator.</summary>
    internal string[] CreateSampleArguments(string emulatorName) =>
        [.. CreateAppHostArguments(), $"Playground:Emulator={emulatorName}"];

    internal Task<IDistributedApplicationTestingBuilder> CreateTestAppHostAsync(CancellationToken cancellationToken) =>
        DistributedApplicationTestingBuilder.CreateAsync<Projects.Aspire_Hosting_LocalStack_Integration_AppHost>(
            CreateAppHostArguments(), cancellationToken);

    internal async Task<string> WriteStartedImageReceiptAsync(
        DistributedApplication app, string resourceName, string scenarioGroup, CancellationToken cancellationToken)
    {
        // The evidence check of a complete run refuses a group that comes twice. Here a run of one class finds it too.
        if (!_recordedGroups.TryAdd(scenarioGroup, 0))
        {
            throw new InvalidOperationException($"Another test recorded the scenario group '{scenarioGroup}'. Give this one its own in common_runtime_tests.json.");
        }

        // Aspire populates the image property from the model in the Starting state. A container ID
        // on the first start proves DCP has reported the container and its spec.
        var update = await app.ResourceNotifications.WaitForResourceAsync(resourceName,
            update => HasContainerId(update.Snapshot) || KnownResourceStates.TerminalStates.Contains(update.Snapshot.State?.Text, StringComparer.Ordinal),
            cancellationToken);

        if (!HasContainerId(update.Snapshot))
        {
            throw new InvalidOperationException($"Resource '{resourceName}' reached '{update.Snapshot.State?.Text}' without a DCP container.");
        }

        var reference = update.Snapshot.Properties.SingleOrDefault(property => property.Name == DcpContainerSnapshotProperties.Image)?.Value as string;
        var expectedReference = $"{ExpectedImage.Registry}/{ExpectedImage.Image}:{ExpectedImage.Tag}";

        if (reference != expectedReference)
        {
            throw new InvalidOperationException($"Expected Aspire to resolve '{expectedReference}' for '{resourceName}', but DCP reported '{reference}'.");
        }

        // The exact reference matches the tag-only preset, so its components are the observed identity.
        return await WriteImageReceiptAsync(ExpectedImage, scenarioGroup, OutputDirectory, cancellationToken);
    }

    private static bool HasContainerId(CustomResourceSnapshot snapshot) =>
        snapshot.Properties.Any(property => property.Name == DcpContainerSnapshotProperties.Id && property.Value is string { Length: > 0 });

    internal static LocalStackRuntimeImage ReadEffectiveImage(IResource resource)
    {
        ArgumentNullException.ThrowIfNull(resource);
        var image = resource.Annotations.OfType<ContainerImageAnnotation>().LastOrDefault()
            ?? throw new InvalidOperationException("The selected resource has no container image annotation.");
        return new LocalStackRuntimeImage(image.Registry ?? LocalStackContainerImageTags.Registry, image.Image, image.Tag, image.SHA256);
    }

    internal Task<string> WriteModelImageReceiptAsync(
        IResource resource, string scenarioGroup, string outputDirectory, CancellationToken cancellationToken = default)
    {
        var image = ReadEffectiveImage(resource);

        if (image != ExpectedImage)
        {
            throw new InvalidOperationException("Selected runtime image differs from the repository's qualified preset.");
        }

        return WriteImageReceiptAsync(image, scenarioGroup, outputDirectory, cancellationToken);
    }

    private async Task<string> WriteImageReceiptAsync(
        LocalStackRuntimeImage image, string scenarioGroup, string outputDirectory, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(outputDirectory);
        var id = Profile == RuntimeTestProfile.Legacy ? "legacy" : "current";
        var path = Path.Combine(outputDirectory, $"{id}-image-{Guid.NewGuid():N}.json");
        var receipt = JsonSerializer.Serialize(new
        {
            schema_version = 2,
            runtime_id = id,
            execution_id = ExecutionId,
            scenario_group = scenarioGroup,
            image = new { registry = image.Registry, image = image.Image, tag = image.Tag, digest = image.Digest },
        });
        await File.WriteAllTextAsync(path, receipt, cancellationToken);
        return path;
    }

    internal static RuntimeTestConfiguration Read(
        string? selector, LocalStackRuntimeCatalog catalog, string? resultsDirectory = null, string? executionId = null)
    {
        var profile = selector switch
        {
            null or "current" => RuntimeTestProfile.Current,
            "legacy" => RuntimeTestProfile.Legacy,
            _ => throw new ArgumentException("Runtime selector must be current or legacy.", nameof(selector)),
        };
        var id = profile == RuntimeTestProfile.Legacy ? "legacy" : "current";
        var image = profile == RuntimeTestProfile.Legacy ? catalog.Legacy : catalog.Current;

        if (string.IsNullOrWhiteSpace(image.Registry) || string.IsNullOrWhiteSpace(image.Image)
            || string.IsNullOrWhiteSpace(image.Tag) || image.Digest is not null)
        {
            throw new InvalidOperationException("A qualified runtime needs a registry, image and version tag, with no digest.");
        }

        var output = resultsDirectory ?? Path.Combine(AppContext.BaseDirectory, "runtime-results", id);
        return new RuntimeTestConfiguration(profile, image, Path.GetFullPath(output), executionId);
    }
}
