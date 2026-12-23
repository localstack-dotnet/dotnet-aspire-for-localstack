namespace LocalStack.Lambda.Frontend;

/// <summary>Reads the links and the analytics events of one cloud.</summary>
internal interface ILinkReader
{
    /// <summary>What the page calls the services of this cloud.</summary>
    public PageNames Names { get; }

    /// <summary>All links, with an access count of zero.</summary>
    public Task<IReadOnlyList<LinkSummary>> ReadLinksAsync(CancellationToken cancellationToken);

    public Task<IReadOnlyList<AnalyticsEventSummary>> ReadAnalyticsEventsAsync(CancellationToken cancellationToken);
}
