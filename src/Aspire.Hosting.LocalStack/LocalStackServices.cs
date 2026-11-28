namespace Aspire.Hosting.LocalStack;

/// <summary>Service names accepted by LocalStack's eager loading configuration.</summary>
public static class LocalStackServices
{
    /// <summary>Amazon S3.</summary>
    public const string S3 = "s3";

    /// <summary>Amazon SQS.</summary>
    public const string Sqs = "sqs";

    /// <summary>Amazon DynamoDB.</summary>
    public const string DynamoDb = "dynamodb";
}
