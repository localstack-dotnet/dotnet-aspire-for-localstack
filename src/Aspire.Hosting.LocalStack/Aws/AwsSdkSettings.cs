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

    /// <summary>Some sign-in tools put it into the shell. boto3 takes it for the end of whatever keys it finds, and stops when it has passed.</summary>
    internal const string CredentialExpiration = "AWS_CREDENTIAL_EXPIRATION";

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
        [AccessKeyId, SecretAccessKey, SessionToken, Profile, DefaultProfile, ConfigFile, CredentialsFile];

    /// <summary>
    /// Whether an AWS SDK can take an identity of the developer from the variable although the keys of the emulator are set. Every SDK that calls
    /// Bedrock prefers a bearer token by default, and boto3 reads one for each service that signs with a token, so the name has only a prefix.
    /// </summary>
    internal static bool BringsAnIdentity(string key, StringComparison comparison) =>
        key.StartsWith("AWS_BEARER_TOKEN_", comparison) || IdentityKeys.Any(name => string.Equals(name, key, comparison));

    private static IReadOnlyList<string> IdentityKeys { get; } =
    [
        "AWS_SECURITY_TOKEN", // The old name of the session token. boto3 prefers it to the new one and sends it with every request that it signs with keys.
        "AWS_WEB_IDENTITY_TOKEN_FILE", // The .NET SDK in version 3 prefers it to the keys, JavaScript takes it for a profile that does not exist.
        "AWS_CONTAINER_CREDENTIALS_FULL_URI", // JavaScript takes both addresses for a profile that does not exist.
        "AWS_CONTAINER_CREDENTIALS_RELATIVE_URI",
    ];

    internal static IReadOnlyList<string> RealAwsHostSuffixes { get; } =
        ["amazonaws.com", "amazonaws.com.cn", "api.aws"];
}
