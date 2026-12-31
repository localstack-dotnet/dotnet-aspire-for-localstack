namespace Aspire.Hosting.LocalStack.Integration.Probe;

/// <summary>The bucket written and the object body read back.</summary>
internal sealed record RoundTripReport(string Bucket, string Content, bool BucketExists);
