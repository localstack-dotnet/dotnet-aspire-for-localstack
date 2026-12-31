using System.Collections.Immutable;
using Aspire.Hosting.LocalStack.Shared;

namespace Aspire.Hosting.LocalStack.Aws.Inventory;

/// <summary>The AWS services that the dashboard knows by name. The key is the name on LocalStack's health page and in an ARN.</summary>
internal static class AwsServices
{
    internal static readonly ImmutableArray<EmulatorService> Known =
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
    internal static EmulatorService Find(string key, bool isRegional = true) =>
        Known.FirstOrDefault(service => string.Equals(service.Key, key, StringComparison.Ordinal)) ?? new(key, key, "resource", "Cube", isRegional);
}
