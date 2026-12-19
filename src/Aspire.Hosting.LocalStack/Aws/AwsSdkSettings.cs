namespace Aspire.Hosting.LocalStack.Aws;

/// <summary>Standard AWS SDK environment variable names that the bridge writes or inspects.</summary>
internal static class AwsSdkSettings
{
    internal const string EndpointUrl = "AWS_ENDPOINT_URL";
    internal const string EndpointUrlPrefix = EndpointUrl + "_";
    internal const string DynamoDbEndpoint = EndpointUrlPrefix + "DYNAMODB";
    internal const string DynamoDbStreamsEndpoint = EndpointUrlPrefix + "DYNAMODB_STREAMS";
    internal const string AccessKeyId = "AWS_ACCESS_KEY_ID";
    internal const string SecretAccessKey = "AWS_SECRET_ACCESS_KEY";
    internal const string SessionToken = "AWS_SESSION_TOKEN";
    internal const string DefaultRegion = "AWS_DEFAULT_REGION";
}
