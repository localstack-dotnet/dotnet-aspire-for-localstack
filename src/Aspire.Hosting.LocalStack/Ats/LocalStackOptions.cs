namespace Aspire.Hosting.LocalStack.Ats;

/// <summary>
/// Options for configuring a LocalStack resource in polyglot AppHosts.
/// </summary>
[AspireDto]
internal sealed class LocalStackOptions
{
    /// <summary>
    /// Gets whether LocalStack is enabled.
    /// When omitted, the value bound from AppHost configuration (default <see langword="true"/>) is kept.
    /// </summary>
    public bool? Enabled { get; init; }

    /// <summary>
    /// Gets the AWS region used by LocalStack sessions.
    /// When omitted, the value bound from AppHost configuration is kept.
    /// </summary>
    public string? Region { get; init; }

    /// <summary>
    /// Gets the AWS access key ID used by LocalStack sessions.
    /// When omitted, the value bound from AppHost configuration is kept.
    /// </summary>
    public string? AccessKeyId { get; init; }

    /// <summary>
    /// Gets the AWS secret access key used by LocalStack sessions.
    /// When omitted, the value bound from AppHost configuration is kept.
    /// </summary>
    public string? SecretAccessKey { get; init; }

    /// <summary>
    /// Gets the AWS session token used by LocalStack sessions.
    /// When omitted, the value bound from AppHost configuration is kept.
    /// </summary>
    public string? SessionToken { get; init; }

    /// <summary>
    /// Gets the connection style every auto-wired workload gets unless it selects its own with
    /// <c>WithAwsConnectionStyle</c>. When omitted, the value bound from AppHost configuration is kept.
    /// </summary>
    public AwsConnectionStyle? ConnectionStyle { get; init; }

    /// <summary>
    /// Gets whether the dashboard shows a row for each AWS service that holds something.
    /// When omitted, the value bound from AppHost configuration (default <see langword="true"/>) is kept.
    /// </summary>
    public bool? ShowResources { get; init; }
}
