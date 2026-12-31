using System.Text;
using Azure.Data.Tables;
using LocalStack.Functions.Frontend;
using OpenTelemetry.Instrumentation.AspNetCore;
using OpenTelemetry.Trace;

const string functionsHttpClientName = "Functions";
const int maxFeedItems = 25;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults(options => options.ConfigureTracingBeforeDefaults(static tracing => tracing.SetSampler(new CommandCenterRefreshSampler())));

builder.Services.Configure<AspNetCoreTraceInstrumentationOptions>(options =>
{
    var previousFilter = options.Filter;

    options.Filter = httpContext =>
        !CommandCenterRefreshTelemetry.ShouldSuppressServerSpan(httpContext.Request)
        && (previousFilter?.Invoke(httpContext) ?? true);
});

builder.AddAzureTableServiceClient("tables");

var functionsBaseUrl = builder.Configuration["Functions:BaseUrl"]
    ?? throw new InvalidOperationException("Missing Functions:BaseUrl");

builder.Services.AddHttpClient(functionsHttpClientName, client => client.BaseAddress = new Uri(functionsBaseUrl));

var app = builder.Build();

app.MapDefaultEndpoints();

app.UseDefaultFiles();
app.UseStaticFiles();

app.MapGet("/api/config", (HttpRequest request) =>
{
    using var telemetryScope = CommandCenterRefreshTelemetry.SuppressIfRefreshTracingDisabled(request);

    return Results.Ok(new ConfigResponse(functionsBaseUrl));
});

app.MapGet("/api/snapshot", async (HttpRequest request, TableServiceClient tables, CancellationToken cancellationToken) =>
{
    using var telemetryScope = CommandCenterRefreshTelemetry.SuppressIfRefreshTracingDisabled(request);

    var (links, analyticsEvents) = await LoadSnapshotDataAsync(tables, cancellationToken).ConfigureAwait(false);
    var timelineEvents = BuildTimelineEvents(links, analyticsEvents);

    return Results.Ok(new CommandCenterSnapshot(links, analyticsEvents, timelineEvents));
});

app.MapGet("/api/links", async (HttpRequest request, TableServiceClient tables, CancellationToken cancellationToken) =>
{
    using var telemetryScope = CommandCenterRefreshTelemetry.SuppressIfRefreshTracingDisabled(request);

    var (links, _) = await LoadSnapshotDataAsync(tables, cancellationToken).ConfigureAwait(false);

    return Results.Ok(links);
});

app.MapGet("/api/analytics", async (HttpRequest request, TableServiceClient tables, CancellationToken cancellationToken) =>
{
    using var telemetryScope = CommandCenterRefreshTelemetry.SuppressIfRefreshTracingDisabled(request);

    var (_, analyticsEvents) = await LoadSnapshotDataAsync(tables, cancellationToken).ConfigureAwait(false);

    return Results.Ok(analyticsEvents);
});

app.MapPost("/api/shorten", async (HttpRequest request, IHttpClientFactory httpClientFactory, CancellationToken cancellationToken) =>
{
    using var reader = new StreamReader(request.Body, Encoding.UTF8);
    var body = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);

    var client = httpClientFactory.CreateClient(functionsHttpClientName);

    try
    {
        using var content = new StringContent(body, Encoding.UTF8, "application/json");
        using var upstreamResponse = await client.PostAsync(new Uri("/shorten", UriKind.Relative), content, cancellationToken).ConfigureAwait(false);
        var responseBody = await upstreamResponse.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

        return Results.Content(responseBody, "application/json", statusCode: (int)upstreamResponse.StatusCode);
    }
    catch (HttpRequestException ex)
    {
        return Results.Problem(detail: ex.Message, statusCode: StatusCodes.Status502BadGateway, title: "Azure Functions unreachable");
    }
});

await app.RunAsync().ConfigureAwait(false);

static async Task<(List<LinkSummary> Links, List<AnalyticsEventSummary> AnalyticsEvents)> LoadSnapshotDataAsync(
    TableServiceClient tables,
    CancellationToken cancellationToken)
{
    var urls = await tables.GetTableClient("Urls").QueryAsync<TableEntity>(cancellationToken: cancellationToken)
        .ToListAsync(cancellationToken).ConfigureAwait(false);
    var allAnalyticsEvents = await tables.GetTableClient("UrlAnalytics").QueryAsync<TableEntity>(cancellationToken: cancellationToken)
        .Select(TableEntityMapper.ToAnalyticsEventSummary).ToListAsync(cancellationToken).ConfigureAwait(false);

    // Counted over the full table, before the feed cap, so counts stay correct once the feed saturates.
    var accessCounts = allAnalyticsEvents
        .Where(analyticsEvent => string.Equals(analyticsEvent.EventType, "url_accessed", StringComparison.Ordinal))
        .GroupBy(analyticsEvent => analyticsEvent.Slug, StringComparer.Ordinal)
        .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);

    List<LinkSummary> links = [.. urls
        .Select(entity => TableEntityMapper.ToLinkSummary(entity, accessCounts.GetValueOrDefault(entity.RowKey)))
        .OrderByDescending(link => link.CreatedAt, StringComparer.Ordinal)
        .Take(maxFeedItems)];

    List<AnalyticsEventSummary> analyticsEvents = [.. allAnalyticsEvents
        .OrderByDescending(analyticsEvent => analyticsEvent.Timestamp, StringComparer.Ordinal)
        .Take(maxFeedItems)];

    return (links, analyticsEvents);
}

static List<TimelineEventSummary> BuildTimelineEvents(
    IEnumerable<LinkSummary> links,
    IEnumerable<AnalyticsEventSummary> analyticsEvents)
{
    List<TimelineEventSummary> timelineEvents = [];

    foreach (var link in links)
    {
        timelineEvents.Add(new TimelineEventSummary(
            link.CreatedAt,
            "LinkCreated",
            link.Slug,
            $"/{link.Slug} created with QR status {link.QrStatus}"));

        if (!string.IsNullOrWhiteSpace(link.QrGeneratedAt))
        {
            timelineEvents.Add(new TimelineEventSummary(
                link.QrGeneratedAt,
                "QrReady",
                link.Slug,
                $"QR PNG stored at {link.QrObjectKey}"));
        }
    }

    foreach (var analyticsEvent in analyticsEvents)
    {
        var eventType = string.Equals(analyticsEvent.EventType, "url_accessed", StringComparison.Ordinal)
            ? "LinkAccessed"
            : "AnalyticsRecorded";

        timelineEvents.Add(new TimelineEventSummary(
            analyticsEvent.Timestamp,
            eventType,
            analyticsEvent.Slug,
            $"{analyticsEvent.EventType} for /{analyticsEvent.Slug}"));
    }

    return [.. timelineEvents
        .OrderByDescending(timelineEvent => timelineEvent.Timestamp, StringComparer.Ordinal)
        .Take(maxFeedItems)];
}
