namespace Aspire.Hosting.LocalStack.Aws;

/// <summary>Standard AWS SDK environment variable names that the bridge writes or inspects.</summary>
internal static class AwsSdkSettings
{
    /// <summary>The global endpoint. Every SDK reads it, so the package never relies on a service-specific key alone.</summary>
    internal const string EndpointUrl = "AWS_ENDPOINT_URL";

    internal const string EndpointUrlPrefix = EndpointUrl + "_";
    internal const string DynamoDbEndpoint = EndpointUrlPrefix + "DYNAMODB";
    internal const string DynamoDbStreamsEndpoint = EndpointUrlPrefix + "DYNAMODB_STREAMS";

    /// <summary>Set by the AWS hosting integration for AgentCore resources, which the emulator does not serve.</summary>
    internal const string BedrockAgentCoreEndpoint = EndpointUrlPrefix + "BEDROCK_AGENTCORE";

    /// <summary>When <c>true</c>, AWS SDKs ignore every endpoint setting in the environment and call real AWS.</summary>
    internal const string IgnoreConfiguredEndpointUrls = "AWS_IGNORE_CONFIGURED_ENDPOINT_URLS";

    /// <summary>The same switch for a .NET client whose options come from <c>GetAWSOptions</c>.</summary>
    internal const string IgnoreConfiguredEndpointUrlsConfig = "AWS__IgnoreConfiguredEndpointUrls";

    /// <summary>An endpoint for a .NET client whose options come from <c>GetAWSOptions</c>. It wins over <see cref="EndpointUrl"/>.</summary>
    internal const string ServiceUrlConfig = "AWS__ServiceURL";

    internal const string AccessKeyId = "AWS_ACCESS_KEY_ID";
    internal const string SecretAccessKey = "AWS_SECRET_ACCESS_KEY";
    internal const string SessionToken = "AWS_SESSION_TOKEN";
    internal const string Region = "AWS_REGION";

    /// <summary>The region key that AWSSDK.Extensions.NETCore.Setup reads through configuration.</summary>
    internal const string RegionConfig = "AWS__Region";

    internal const string DefaultRegion = "AWS_DEFAULT_REGION";
    internal const string Profile = "AWS_PROFILE";

    /// <summary>boto3 prefers it to <see cref="Profile"/>.</summary>
    internal const string DefaultProfile = "AWS_DEFAULT_PROFILE";

    internal const string ConfigFile = "AWS_CONFIG_FILE";
    internal const string CredentialsFile = "AWS_SHARED_CREDENTIALS_FILE";

    /// <summary>The profile key that AWSSDK.Extensions.NETCore.Setup reads through configuration.</summary>
    internal const string ProfileConfig = "AWS__Profile";

    /// <summary>The legacy profile key that AWSSDK.Extensions.NETCore.Setup also reads through configuration.</summary>
    internal const string LegacyProfileConfig = "AWS__AWSProfileName";

    internal const string Ec2MetadataDisabled = "AWS_EC2_METADATA_DISABLED";

    internal const string CredentialsDirectoryName = ".aws";

    /// <summary>Whether .NET configuration, which ignores case and reads "__" as ":", takes both names as one key.</summary>
    internal static bool IsSameConfigurationKey(string left, string right) =>
        string.Equals(ConfigurationKey(left), ConfigurationKey(right), StringComparison.OrdinalIgnoreCase);

    private static string ConfigurationKey(string name) => name.Replace("__", ":", StringComparison.Ordinal);

    internal static IReadOnlyList<string> CredentialAndProfileKeys { get; } =
        [AccessKeyId, SecretAccessKey, SessionToken, Profile];

    internal static IReadOnlyList<string> RealAwsHostSuffixes { get; } =
        ["amazonaws.com", "amazonaws.com.cn", "api.aws"];
}
