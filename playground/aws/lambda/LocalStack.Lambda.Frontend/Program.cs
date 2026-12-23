using System.Text;
using Amazon.DynamoDBv2;
using Azure.Data.Tables;
using LocalStack.Client.Extensions;
using LocalStack.Lambda.Frontend;
using OpenTelemetry.Instrumentation.AspNetCore;
using OpenTelemetry.Trace;

const string apiGatewayHttpClientName = "ApiGateway";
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

// The AppHost says which cloud the page reads from. An emulator is no different from the real cloud here.
if (string.Equals(builder.Configuration["Frontend:Cloud"], "azure", StringComparison.OrdinalIgnoreCase))
{
    builder.AddAzureTableServiceClient("tables");
    builder.Services.AddSingleton<ILinkReader>(static services => new TableStorageLinkReader(services.GetRequiredService<TableServiceClient>()));
}
else
{
    var urlsTableName = builder.Configuration["AWS:Resources:UrlsTableName"]
        ?? throw new InvalidOperationException("Missing AWS:Resources:UrlsTableName");
    var analyticsTableName = builder.Configuration["AWS:Resources:AnalyticsTableName"]
        ?? throw new InvalidOperationException("Missing AWS:Resources:AnalyticsTableName");
    builder.Services.AddLocalStack(builder.Configuration);
    builder.Services.AddAwsService<IAmazonDynamoDB>();
    builder.Services.AddSingleton<ILinkReader>(services =>
        new DynamoDbLinkReader(services.GetRequiredService<IAmazonDynamoDB>(), urlsTableName, analyticsTableName));
}

var apiGatewayBaseUrl = builder.Configuration["ApiGateway:BaseUrl"]
    ?? throw new InvalidOperationException("Missing ApiGateway:BaseUrl");

builder.Services.AddHttpClient(apiGatewayHttpClientName, client => client.BaseAddress = new Uri(apiGatewayBaseUrl));

var app = builder.Build();

app.MapDefaultEndpoints();

app.UseDefaultFiles();
app.UseStaticFiles();

app.MapGet("/api/config", (HttpRequest request, ILinkReader reader) =>
{
    using var telemetryScope = CommandCenterRefreshTelemetry.SuppressIfRefreshTracingDisabled(request);

    return Results.Ok(new ConfigResponse(apiGatewayBaseUrl, reader.Names));
});

app.MapGet("/api/snapshot", async (HttpRequest request, ILinkReader reader, CancellationToken cancellationToken) =>
{
    using var telemetryScope = CommandCenterRefreshTelemetry.SuppressIfRefreshTracingDisabled(request);

    var (links, analyticsEvents) = await LoadSnapshotDataAsync(reader, cancellationToken).ConfigureAwait(false);
    var timelineEvents = BuildTimelineEvents(links, analyticsEvents);

    return Results.Ok(new CommandCenterSnapshot(links, analyticsEvents, timelineEvents));
});

app.MapGet("/api/links", async (HttpRequest request, ILinkReader reader, CancellationToken cancellationToken) =>
{
    using var telemetryScope = CommandCenterRefreshTelemetry.SuppressIfRefreshTracingDisabled(request);

    var (links, _) = await LoadSnapshotDataAsync(reader, cancellationToken).ConfigureAwait(false);

    return Results.Ok(links);
});

app.MapGet("/api/analytics", async (HttpRequest request, ILinkReader reader, CancellationToken cancellationToken) =>
{
    using var telemetryScope = CommandCenterRefreshTelemetry.SuppressIfRefreshTracingDisabled(request);

    var (_, analyticsEvents) = await LoadSnapshotDataAsync(reader, cancellationToken).ConfigureAwait(false);

    return Results.Ok(analyticsEvents);
});

app.MapPost("/api/shorten", async (HttpRequest request, ILinkReader reader, IHttpClientFactory httpClientFactory, CancellationToken cancellationToken) =>
{
    using var bodyReader = new StreamReader(request.Body, Encoding.UTF8);
    var body = await bodyReader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);

    var client = httpClientFactory.CreateClient(apiGatewayHttpClientName);

    try
    {
        using var content = new StringContent(body, Encoding.UTF8, "application/json");
        using var upstreamResponse = await client.PostAsync(new Uri("/shorten", UriKind.Relative), content, cancellationToken).ConfigureAwait(false);
        var responseBody = await upstreamResponse.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

        return Results.Content(responseBody, "application/json", statusCode: (int)upstreamResponse.StatusCode);
    }
    catch (HttpRequestException ex)
    {
        return Results.Problem(detail: ex.Message, statusCode: StatusCodes.Status502BadGateway, title: $"{reader.Names.Entry.Label} unreachable");
    }
});

await app.RunAsync().ConfigureAwait(false);

static async Task<(List<LinkSummary> Links, List<AnalyticsEventSummary> AnalyticsEvents)> LoadSnapshotDataAsync(
    ILinkReader reader,
    CancellationToken cancellationToken)
{
    var allLinks = await reader.ReadLinksAsync(cancellationToken).ConfigureAwait(false);
    var allAnalyticsEvents = await reader.ReadAnalyticsEventsAsync(cancellationToken).ConfigureAwait(false);

    // Counted over the full scan, before the feed cap, so counts stay correct once the feed saturates.
    var accessCounts = allAnalyticsEvents
        .Where(analyticsEvent => string.Equals(analyticsEvent.EventType, "url_accessed", StringComparison.Ordinal))
        .GroupBy(analyticsEvent => analyticsEvent.Slug, StringComparer.Ordinal)
        .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);

    List<LinkSummary> links = [.. allLinks
        .Select(link => link with { AccessCount = accessCounts.GetValueOrDefault(link.Slug) })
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
