using System.Globalization;
using Azure.Data.Tables;

namespace LocalStack.Lambda.Frontend;

internal sealed class TableStorageLinkReader(TableServiceClient tables) : ILinkReader
{
    public PageNames Names { get; } = new()
    {
        Description = "Request pipeline: Azure Functions answers the requests; a queue message starts the QR generator, which writes to Blob Storage; a second queue feeds the Analyzer into the UrlAnalytics table.",
        Entry = new("Azure Functions", "HTTP triggers"),
        Shortener = new("shorten ƒ"),
        Redirector = new("redirect ƒ"),
        Links = new("Table Storage", "Urls"),
        QrGenerator = new("generate-qr ƒ"),
        Images = new("Blob Storage", "qr-codes"),
        Queue = new("Queue Storage", "url-analytics-events"),
        Analyzer = new("analyze ƒ"),
        Analytics = new("Table Storage", "UrlAnalytics"),
        QrTrigger = "queue qr-jobs",
        QrTriggerComesFromLinks = false,
        RawLink = "Raw table entity (Urls)",
        RawAnalyticsEvent = "Raw table entity (UrlAnalytics)",
    };

    public Task<IReadOnlyList<LinkSummary>> ReadLinksAsync(CancellationToken cancellationToken) => ReadAsync("Urls", static entity => new LinkSummary(
        entity.RowKey,
        entity.GetString("Url"),
        entity.GetString("CreatedAt"),
        entity.GetString("QrStatus"),
        entity.GetString("QrObjectKey"),
        entity.GetString("QrGeneratedAt"),
        AccessCount: 0,
        ToRawItem(entity)), cancellationToken);

    public Task<IReadOnlyList<AnalyticsEventSummary>> ReadAnalyticsEventsAsync(CancellationToken cancellationToken) => ReadAsync("UrlAnalytics", static entity => new AnalyticsEventSummary(
        entity.RowKey,
        entity.Timestamp!.Value.UtcDateTime.ToString("O", CultureInfo.InvariantCulture),
        entity.GetString("EventType"),
        entity.PartitionKey,
        entity.GetString("OriginalUrl"),
        entity.GetString("UserAgent"),
        entity.GetString("IpAddress"),
        ToRawItem(entity)), cancellationToken);

    private async Task<IReadOnlyList<T>> ReadAsync<T>(string table, Func<TableEntity, T> read, CancellationToken cancellationToken)
    {
        List<T> items = [];
        await foreach (var entity in tables.GetTableClient(table).QueryAsync<TableEntity>(cancellationToken: cancellationToken).ConfigureAwait(false))
        {
            items.Add(read(entity));
        }

        return items;
    }

    private static Dictionary<string, object?> ToRawItem(TableEntity entity) => entity
        .OrderBy(property => property.Key, StringComparer.Ordinal)
        .ToDictionary(property => property.Key, property => (object?)property.Value, StringComparer.Ordinal);
}
