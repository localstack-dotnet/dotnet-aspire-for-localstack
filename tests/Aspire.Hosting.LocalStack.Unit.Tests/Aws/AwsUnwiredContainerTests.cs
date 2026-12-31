using System.Runtime.InteropServices;
using static Aspire.Hosting.LocalStack.Unit.Tests.Aws.AwsIdentitySentinelTests;

namespace Aspire.Hosting.LocalStack.Unit.Tests.Aws;

/// <summary>What a container that is not wired must not bring along: credentials, a profile, or the folder with both.</summary>
public sealed class AwsUnwiredContainerTests
{
    [Test]
    [Arguments("AWS_ACCESS_KEY_ID", false)]
    [Arguments("AWS_SECRET_ACCESS_KEY", false)]
    [Arguments("AWS_SESSION_TOKEN", false)]
    [Arguments("AWS_SECURITY_TOKEN", false)]
    [Arguments("AWS_PROFILE", false)]
    [Arguments("AWS_DEFAULT_PROFILE", false)]
    [Arguments("AWS_CONFIG_FILE", false)]
    [Arguments("AWS_SHARED_CREDENTIALS_FILE", false)]
    [Arguments("AWS__Profile", false)]
    [Arguments("AWS__PROFILE", false)]
    [Arguments("AWS__AWSProfileName", false)]
    [Arguments("aws__awsprofilename", false)]
    [Arguments("AWS:Profile", false)]
    [Arguments("AWS_ACCESS_KEY_ID", true)]
    public async Task Container_That_Is_Not_Auto_Wired_With_Credential_Keys_Fails_Its_Start(string key, bool empty)
    {
        var builder = CreateEnabledBuilder();
        var container = builder.AddContainer(WorkloadName, TestImage).WithEnvironment(key, empty ? string.Empty : SyntheticCredential);
        await using var app = builder.Build();
        await AwsBridgeTests.PublishBeforeStartAsync(app);

        var error = await Assert.ThrowsAsync<DistributedApplicationException>(() => EvaluateCallbacksAsync(builder, container.Resource));

        await Assert.That(error!.Message).Contains(WorkloadName).And.Contains(key).And.DoesNotContain(SyntheticCredential);
    }

    [Test]
    public async Task Native_Credential_Keys_Follow_The_Host_Environment_Casing()
    {
        const string key = "aws_access_key_id";
        var builder = CreateEnabledBuilder();
        var container = builder.AddContainer(WorkloadName, TestImage).WithEnvironment(key, SyntheticCredential);
        await using var app = builder.Build();
        await AwsBridgeTests.PublishBeforeStartAsync(app);

        if (OperatingSystem.IsWindows())
        {
            var error = await Assert.ThrowsAsync<DistributedApplicationException>(() => EvaluateCallbacksAsync(builder, container.Resource));
            await Assert.That(error!.Message).Contains(key);
        }
        else
        {
            await EvaluateCallbacksAsync(builder, container.Resource);
        }
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task Container_That_Is_Not_Auto_Wired_With_An_Aws_Bind_Mount_Fails_Before_Start(bool matchSource)
    {
        var builder = CreateEnabledBuilder();
        var source = Path.GetFullPath(matchSource ? Path.Combine("home", ".aws", "config") : "data");
        var target = matchSource ? "/container/data" : "/root/.aws";
        builder.AddContainer(WorkloadName, TestImage)
            .WithAnnotation(new ContainerMountAnnotation(source, target, ContainerMountType.BindMount, isReadOnly: true));
        await using var app = builder.Build();

        var error = await Assert.That(() => AwsBridgeTests.PublishBeforeStartAsync(app)).ThrowsExactly<DistributedApplicationException>();

        await Assert.That(error!.Message).Contains(WorkloadName).And.Contains(".aws").And.DoesNotContain(source);
    }

    [Test]
    [Arguments(".aws", "/container/data")]
    [Arguments(null, "/root/.aws")]
    public async Task Container_That_Is_Not_Auto_Wired_With_An_Aws_Volume_Fails_Before_Start(string? source, string target)
    {
        var builder = CreateEnabledBuilder();
        builder.AddContainer(WorkloadName, TestImage)
            .WithAnnotation(new ContainerMountAnnotation(source, target, ContainerMountType.Volume, isReadOnly: false));
        await using var app = builder.Build();

        var error = await Assert.That(() => AwsBridgeTests.PublishBeforeStartAsync(app)).ThrowsExactly<DistributedApplicationException>();

        await Assert.That(error!.Message).Contains(WorkloadName).And.Contains(".aws");
    }

    /// <summary>Another package can add the mount late, together with its container or to one that was inspected already.</summary>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Container_With_An_Aws_Mount_Added_Late_Stops_AppHost_Start(bool wasInspected)
    {
        // This builder points at a nonexistent DCP binary, so a missed rejection cannot launch anything.
        var builder = CreateEnabledBuilder();
        var mount = new ContainerMountAnnotation(null, "/root/.aws", ContainerMountType.Volume, isReadOnly: false);

        if (wasInspected)
        {
            var container = builder.AddContainer(WorkloadName, TestImage);
            builder.Services.AddHostedService(_ => new StartupProbe(() =>
            {
                container.WithAnnotation(mount);
                return Task.CompletedTask;
            }));
        }
        else
        {
            AwsBridgeTests.AddBeforeStartSubscriber(builder, (_, _) =>
            {
                builder.AddContainer(WorkloadName, TestImage).WithAnnotation(mount);
                return Task.CompletedTask;
            });
        }

        await using var app = builder.Build();

        var error = await Assert.That(() => app.StartAsync()).ThrowsExactly<DistributedApplicationException>();

        await Assert.That(error!.Message).Contains($"Container '{WorkloadName}' mounts a '.aws' path without an AWS connection style");
    }

    [Test]
    public async Task Mount_Without_An_Aws_Path_Segment_Does_Not_Fail()
    {
        var builder = CreateEnabledBuilder();
        var container = builder.AddContainer(WorkloadName, TestImage)
            .WithAnnotation(new ContainerMountAnnotation(Path.GetFullPath("cache.aws"), "/data/.awsome", ContainerMountType.BindMount, isReadOnly: true));
        await using var app = builder.Build();

        await AwsBridgeTests.PublishBeforeStartAsync(app);

        await GetLastCallbackAsync(container.Resource, expectedCount: 1);
    }

    [Test]
    [Arguments("WINDOWS", "/home/.AWS/config", ContainerMountType.BindMount, "/data", true)]
    [Arguments("OSX", "/home/.AWS/config", ContainerMountType.BindMount, "/data", true)]
    [Arguments("LINUX", "/home/.AWS/config", ContainerMountType.BindMount, "/data", false)]
    [Arguments("WINDOWS", ".AWS", ContainerMountType.Volume, "/root/.AWS", false)]
    [Arguments("OSX", ".AWS", ContainerMountType.Volume, "/root/.AWS", false)]
    public async Task Mount_Casing_Depends_On_Host_Platform_Only_For_Bind_Sources(
        string platform, string source, ContainerMountType type, string target, bool rejects)
    {
        var builder = AwsBridgeTests.CreateRunBuilder();
        builder.AddContainer(WorkloadName, TestImage)
            .WithAnnotation(new ContainerMountAnnotation(source, target, type, isReadOnly: true));
        await using var app = builder.Build();
        var model = app.Services.GetRequiredService<DistributedApplicationModel>();

        if (rejects)
        {
            var error = await Assert.That(() => AwsWorkloadInspection.CheckMounts(model.Resources, OSPlatform.Create(platform)))
                .ThrowsExactly<DistributedApplicationException>();
            await Assert.That(error!.Message).Contains(WorkloadName).And.DoesNotContain(source);
        }
        else
        {
            await Assert.That(() => AwsWorkloadInspection.CheckMounts(model.Resources, OSPlatform.Create(platform))).ThrowsNothing();
        }
    }
}
