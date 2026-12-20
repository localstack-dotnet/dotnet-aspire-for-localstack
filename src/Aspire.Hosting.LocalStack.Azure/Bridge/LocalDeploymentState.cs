using Aspire.Hosting.Pipelines;
using Microsoft.Extensions.DependencyInjection;

namespace Aspire.Hosting.LocalStack.Azure.Bridge;

/// <summary>
/// Decorates Aspire's <see cref="IDeploymentStateManager"/> so local Azure deployment sections
/// (<c>Azure</c> and <c>Azure:Deployments:*</c>) stay strictly in memory for the current run while
/// delegating parameter and other non-Azure sections to the underlying manager.
/// </summary>
internal sealed class LocalDeploymentState(IDeploymentStateManager inner) : IDeploymentStateManager
{
    private readonly Dictionary<string, DeploymentStateSection> _sections = [with(StringComparer.OrdinalIgnoreCase)];
    private readonly Lock _sync = new();

    public string? StateFilePath => inner.StateFilePath;

    internal static void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        var existing = services.LastOrDefault(static descriptor => descriptor.ServiceType == typeof(IDeploymentStateManager));
        if (existing is null || existing.ImplementationType == typeof(LocalDeploymentState))
        {
            return;
        }

        services.Remove(existing);
        services.AddSingleton<IDeploymentStateManager>(sp =>
        {
            var innerManager = ResolveInner(sp, existing);
            return innerManager is LocalDeploymentState alreadyWrapped
                ? alreadyWrapped
                : new LocalDeploymentState(innerManager);
        });
    }

    public Task<DeploymentStateSection> AcquireSectionAsync(string sectionName, CancellationToken cancellationToken = default) =>
        ReadSectionAsync(sectionName, currentOnly: false, cancellationToken);

    public Task<DeploymentStateSection> AcquireCurrentSectionAsync(string sectionName, CancellationToken cancellationToken = default) =>
        ReadSectionAsync(sectionName, currentOnly: true, cancellationToken);

    public Task SaveSectionAsync(DeploymentStateSection section, CancellationToken cancellationToken = default) =>
        WriteSectionAsync(section, deleting: false, cancellationToken);

    public Task DeleteSectionAsync(DeploymentStateSection section, CancellationToken cancellationToken = default) =>
        WriteSectionAsync(section, deleting: true, cancellationToken);

    public Task ClearAllStateAsync(CancellationToken cancellationToken = default) =>
        throw new NotSupportedException(
            "Local Azure deployment state is kept in memory per run and cannot clear persisted non-Azure sections selectively.");

    internal static bool IsAzureDeploymentSection(string sectionName) =>
        string.Equals(sectionName, "Azure", StringComparison.OrdinalIgnoreCase)
        || sectionName.StartsWith("Azure:Deployments:", StringComparison.OrdinalIgnoreCase);

    private Task<DeploymentStateSection> ReadSectionAsync(string sectionName, bool currentOnly, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sectionName);

        if (!IsAzureDeploymentSection(sectionName))
        {
            return currentOnly
                ? inner.AcquireCurrentSectionAsync(sectionName, cancellationToken)
                : inner.AcquireSectionAsync(sectionName, cancellationToken);
        }

        cancellationToken.ThrowIfCancellationRequested();
        lock (_sync)
        {
            _sections.TryGetValue(sectionName, out var stored);
            var clone = stored?.Data.DeepClone().AsObject();
            return Task.FromResult(new DeploymentStateSection(sectionName, clone, stored?.Version ?? 0));
        }
    }

    private Task WriteSectionAsync(DeploymentStateSection section, bool deleting, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(section);

        if (!IsAzureDeploymentSection(section.SectionName))
        {
            return deleting
                ? inner.DeleteSectionAsync(section, cancellationToken)
                : inner.SaveSectionAsync(section, cancellationToken);
        }

        cancellationToken.ThrowIfCancellationRequested();
        lock (_sync)
        {
            var currentVersion = _sections.GetValueOrDefault(section.SectionName)?.Version ?? 0;
            if (section.Version != currentVersion)
            {
                throw new InvalidOperationException(
                    $"Local Azure deployment state version conflict for section '{section.SectionName}' (expected {currentVersion}, got {section.Version}).");
            }

            section.Version++;
            var nextData = deleting ? [] : section.Data.DeepClone().AsObject();
            _sections[section.SectionName] = new DeploymentStateSection(section.SectionName, nextData, section.Version);
            return Task.CompletedTask;
        }
    }

    private static IDeploymentStateManager ResolveInner(IServiceProvider sp, ServiceDescriptor descriptor)
    {
        if (descriptor.ImplementationInstance is IDeploymentStateManager instance)
        {
            return instance;
        }

        if (descriptor.ImplementationFactory is not null)
        {
            return (IDeploymentStateManager)descriptor.ImplementationFactory(sp);
        }

        if (descriptor.ImplementationType is not null)
        {
            return (IDeploymentStateManager)ActivatorUtilities.CreateInstance(sp, descriptor.ImplementationType);
        }

        throw new InvalidOperationException("Unable to decorate IDeploymentStateManager because its registration has no implementation.");
    }
}
