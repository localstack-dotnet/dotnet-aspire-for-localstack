namespace LocalStack.Functions.UrlShortener;

/// <summary>The AppHost creates the container and the queues, <see cref="TableCreator"/> creates the tables.</summary>
internal static class StorageNames
{
    internal const string QrImages = "qr-codes";
    internal const string QrJobs = "qr-jobs";
    internal const string AnalyticsEvents = "url-analytics-events";
    internal const string Links = "Urls";
    internal const string Analytics = "UrlAnalytics";

    /// <summary>All links are in one partition, so that a slug alone finds its link.</summary>
    internal const string LinksPartition = "link";
}
