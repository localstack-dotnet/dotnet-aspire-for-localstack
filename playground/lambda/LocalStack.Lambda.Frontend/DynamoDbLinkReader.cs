using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;

namespace LocalStack.Lambda.Frontend;

internal sealed class DynamoDbLinkReader(IAmazonDynamoDB dynamoDb, string urlsTableName, string analyticsTableName) : ILinkReader
{
    public PageNames Names { get; } = new()
    {
        Description = "Request pipeline: API Gateway routes to the UrlShortener and Redirector lambdas; DynamoDB Streams feed the QR generator into S3; SQS feeds the Analyzer into the UrlAnalytics table.",
        Entry = new("API Gateway", "emulator"),
        Shortener = new("UrlShortener λ"),
        Redirector = new("Redirector λ"),
        Links = new("DynamoDB", "Urls"),
        QrGenerator = new("QrCodeGenerator λ"),
        Images = new("S3", "qr-bucket"),
        Queue = new("SQS", "url-analytics-events"),
        Analyzer = new("Analyzer λ"),
        Analytics = new("DynamoDB", "UrlAnalytics"),
        QrTrigger = "DDB Streams",
        QrTriggerComesFromLinks = true,
        RawLink = "Raw DynamoDB item (Urls)",
        RawAnalyticsEvent = "Raw DynamoDB item (UrlAnalytics)",
    };

    public async Task<IReadOnlyList<LinkSummary>> ReadLinksAsync(CancellationToken cancellationToken)
    {
        var scan = await dynamoDb.ScanAsync(new ScanRequest { TableName = urlsTableName }, cancellationToken).ConfigureAwait(false);
        return [.. scan.Items.Select(DynamoDbItemMapper.ToLinkSummary)];
    }

    public async Task<IReadOnlyList<AnalyticsEventSummary>> ReadAnalyticsEventsAsync(CancellationToken cancellationToken)
    {
        var scan = await dynamoDb.ScanAsync(new ScanRequest { TableName = analyticsTableName }, cancellationToken).ConfigureAwait(false);
        return [.. scan.Items.Select(DynamoDbItemMapper.ToAnalyticsEventSummary)];
    }
}
