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

    /// <summary>Amazon SNS.</summary>
    public const string Sns = "sns";

    /// <summary>AWS Lambda.</summary>
    public const string Lambda = "lambda";

    /// <summary>AWS CloudFormation.</summary>
    public const string CloudFormation = "cloudformation";

    /// <summary>AWS Identity and Access Management.</summary>
    public const string Iam = "iam";

    /// <summary>AWS Security Token Service.</summary>
    public const string Sts = "sts";

    /// <summary>AWS Systems Manager.</summary>
    public const string Ssm = "ssm";
}
