namespace LocalStack.Functions.UrlShortener;

/// <summary>The message in the analytics queue. The type is <c>url_created</c> or <c>url_accessed</c>, the target is the long address.</summary>
public sealed record AnalyticsEvent(string EventType, string Slug, string Target, string UserAgent, string IpAddress);
