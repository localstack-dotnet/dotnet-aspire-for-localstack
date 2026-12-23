using System.Collections.Immutable;

namespace Aspire.Hosting.LocalStack.Aws.Inventory;

/// <summary>An AWS service in the words of the dashboard.</summary>
/// <param name="Key">The name of the service on LocalStack's health page and in an ARN.</param>
/// <param name="Title">The name that a person knows.</param>
/// <param name="Kind">What the service holds, in the singular.</param>
/// <param name="Icon">The FluentUI icon of the row.</param>
/// <param name="IsRegional">False when a listing returns the resources of every region.</param>
internal sealed record AwsService(string Key, string Title, string Kind, string Icon, bool IsRegional = true)
{
    internal static readonly ImmutableArray<AwsService> Known =
    [
        new("dynamodb", "DynamoDB", "table", "Table"),
        new("lambda", "Lambda", "function", "Flash"),
        new("s3", "S3", "bucket", "Archive", IsRegional: false),
        new("secretsmanager", "Secrets Manager", "secret", "Key"),
        new("sns", "SNS", "topic", "Megaphone"),
        new("sqs", "SQS", "queue", "MailInbox"),
        new("ssm", "Parameter Store", "parameter", "Options"),
    ];

    /// <summary>A service without words of ours keeps the name that the emulator gives it.</summary>
    internal static AwsService Find(string key, bool isRegional = true) =>
        Known.FirstOrDefault(service => string.Equals(service.Key, key, StringComparison.Ordinal)) ?? new(key, key, "resource", "Cube", isRegional);
}
