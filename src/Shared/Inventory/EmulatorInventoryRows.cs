using System.Collections.Immutable;
using System.Globalization;
using Aspire.Hosting.ApplicationModel;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Aspire.Hosting.LocalStack.Shared;

/// <summary>Keeps one row for each service up to date while the emulator is healthy.</summary>
internal sealed partial class EmulatorInventoryRows(
    DistributedApplicationModel model, ResourceNotificationService notifications, IHttpClientFactory clients, ResourceLoggerService loggers) : BackgroundService
{
    internal static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);

    /// <summary>The dashboard draws a row below the resource with this id. Aspire sets it only for resources in the model.</summary>
    private const string ParentName = "resource.parentName";

    /// <summary>The dashboard shows the highest number first. Without it, the order changes from start to start.</summary>
    private const string DisplayOrder = "resource.displayOrder";

    private readonly List<EmulatorServiceRow> _rows = [.. model.Resources.OfType<EmulatorServiceRow>()];
    private string? _reported;

    /// <summary>Rows in the model follow the state of the emulator, and the command line and agents see them.</summary>
    internal static void AddTo(IDistributedApplicationBuilder builder, DistributedApplicationModel model, IEmulatorWithInventory emulator,
        Action<IResourceBuilder<EmulatorServiceRow>>? configure = null)
    {
        if (model.Resources.OfType<EmulatorServiceRow>().Any())
        {
            return;
        }

        foreach (var service in emulator.KnownServices)
        {
            var row = EmulatorServiceRow.Create(service, emulator, model.Resources);
            configure?.Invoke(builder.CreateResourceBuilder(row));
            model.Resources.Add(row);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_rows.Count == 0)
        {
            return;
        }

        using var timer = new PeriodicTimer(Interval);
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
        {
            await RefreshAsync(_rows[0].Parent, stoppingToken).ConfigureAwait(false);
        }
    }

    internal async Task RefreshAsync(IEmulatorWithInventory emulator, CancellationToken cancellationToken)
    {
        if (!notifications.TryGetCurrentState(emulator.Name, out var current))
        {
            return;
        }

        if (current.Snapshot.HealthStatus is not HealthStatus.Healthy)
        {
            // Aspire does this only for the rows in the model.
            foreach (var row in _rows)
            {
                await notifications.PublishUpdateAsync(row, snapshot => snapshot with { State = current.Snapshot.State }).ConfigureAwait(false);
            }

            return;
        }

        ImmutableArray<ServiceInventory> inventory;
        try
        {
            inventory = await EmulatorInventory.ReadAsync(emulator, clients, cancellationToken).ConfigureAwait(false);
            _reported = null;
        }
        catch (Exception failure) when (!cancellationToken.IsCancellationRequested)
        {
            // An exception that leaves a background service ends the AppHost.
            if (_reported != failure.Message)
            {
                _reported = failure.Message;
                LogListingFailed(loggers.GetLogger(emulator), failure.Message);
            }

            return;
        }

        foreach (var (index, service) in inventory.Index())
        {
            await ShowAsync(Row(service.Service, emulator), service, -index, emulator.Region, current).ConfigureAwait(false);
        }

        foreach (var row in _rows.Where(row => !inventory.Any(service => service.Service.Key == row.Service.Key)))
        {
            await notifications.PublishUpdateAsync(row, static snapshot => snapshot with { IsHidden = true }).ConfigureAwait(false);
        }
    }

    /// <summary>Floci lists services that have no row in the model. Their rows live only in the dashboard.</summary>
    private EmulatorServiceRow Row(EmulatorService service, IEmulatorWithInventory emulator)
    {
        if (_rows.Find(row => row.Service.Key == service.Key) is { } existing)
        {
            return existing;
        }

        var row = EmulatorServiceRow.Create(service, emulator, model.Resources);
        _rows.Add(row);
        return row;
    }

    /// <summary>Aspire tells the dashboard only when something changed.</summary>
    private Task ShowAsync(EmulatorServiceRow row, ServiceInventory service, int order, string? region, ResourceEvent emulator) =>
        notifications.PublishUpdateAsync(row, snapshot => snapshot with
        {
            IsHidden = false,
            State = emulator.Snapshot.State,
            StartTimeStamp = emulator.Snapshot.StartTimeStamp,
            Properties =
            [
                .. snapshot.Properties.Where(static property => property.Name is not (ParentName or DisplayOrder) && property.Name != CustomResourceKnownProperties.Source && !property.Name.StartsWith("item.", StringComparison.Ordinal)),
                new ResourcePropertySnapshot(ParentName, emulator.ResourceId),
                new ResourcePropertySnapshot(DisplayOrder, order.ToString(CultureInfo.InvariantCulture)),
                new ResourcePropertySnapshot(CustomResourceKnownProperties.Source, service.CountWithNames(region)),
                .. service.Items.Select((item, position) => new ResourcePropertySnapshot($"item.{item.Address}", item.Address) { DisplayName = service.NameOf(item), IsHighlighted = true, SortOrder = position }),
            ],
        });

    [LoggerMessage(Level = LogLevel.Warning, Message = "The dashboard does not show what is inside the emulator, because it could not be read: {Reason}")]
    private static partial void LogListingFailed(ILogger logger, string reason);
}
