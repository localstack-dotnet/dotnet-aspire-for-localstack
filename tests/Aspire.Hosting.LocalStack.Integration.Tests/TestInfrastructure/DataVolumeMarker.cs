namespace Aspire.Hosting.LocalStack.Integration.Tests.TestInfrastructure;

internal sealed record DataVolumeMarker(string Bucket, string Key, string Body, string QueueName, string TableName)
{
    internal static DataVolumeMarker CreateUnique(string prefix)
    {
        var suffix = Guid.NewGuid().ToString("N")[..12];
        return new DataVolumeMarker(
            $"{prefix}-{suffix}",
            "marker.txt",
            $"{prefix}-persistent-marker-bytes",
            $"{prefix}-q-{suffix}",
            $"{prefix}-t-{suffix}");
    }
}
