namespace Aspire.Hosting.LocalStack.Integration.Tests.TestInfrastructure;

/// <summary>The probe's S3 round trip.</summary>
internal sealed record ProbeRoundTrip(string Bucket, string Content, bool BucketExists);
