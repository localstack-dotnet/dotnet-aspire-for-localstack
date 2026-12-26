using System.Reflection;
using System.Runtime.CompilerServices;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Eventing;
using Aspire.Hosting.Pipelines;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Aspire.Hosting.LocalStack.Aws.Cdk;

/// <summary>Lets a resource factory configure a detached resource without changing the built AppHost.</summary>
internal sealed class DetachedResourceBuilder(IDistributedApplicationBuilder builder) : IDistributedApplicationBuilder
{
    public IServiceCollection Services { get; } = new ServiceCollection();

    public IResourceBuilder<T> AddResource<T>(T resource) where T : IResource => builder.CreateResourceBuilder(resource);

    public ConfigurationManager Configuration => throw Unsupported();
    public string AppHostDirectory => throw Unsupported();
    public Assembly? AppHostAssembly => throw Unsupported();
    public IHostEnvironment Environment => throw Unsupported();
    public IDistributedApplicationEventing Eventing => throw Unsupported();
    public DistributedApplicationExecutionContext ExecutionContext => throw Unsupported();
    public IResourceCollection Resources => throw Unsupported();
    public IDistributedApplicationPipeline Pipeline => throw Unsupported();
    public IFileSystemService FileSystemService => throw Unsupported();
    public IUserSecretsManager UserSecretsManager => throw Unsupported();
    public IResourceBuilder<T> CreateResourceBuilder<T>(T resource) where T : IResource => throw Unsupported();
    public DistributedApplication Build() => throw Unsupported();

    private static NotSupportedException Unsupported([CallerMemberName] string? member = null) =>
        new($"The detached resource factory cannot use {member} on the AppHost builder.");
}
