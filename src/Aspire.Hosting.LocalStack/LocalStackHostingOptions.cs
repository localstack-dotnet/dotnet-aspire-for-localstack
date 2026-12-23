namespace Aspire.Hosting.LocalStack;

/// <summary>
/// Package-owned options for configuring a LocalStack resource.
/// Designed to be used with ConfigurationBinder, C# callbacks, and fluent extension methods.
/// </summary>
public sealed class LocalStackHostingOptions
{
    /// <summary>
    /// Gets or sets whether LocalStack is enabled.
    /// Defaults to <see langword="true"/>. When disabled, no resource is added to the application model.
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Gets or sets the AWS region used by LocalStack sessions.
    /// When unset, the referenced AWS SDK region or the emulator's default is used.
    /// </summary>
    public string? Region { get; set; }

    /// <summary>
    /// Gets or sets the AWS access key ID used by LocalStack sessions.
    /// Default: <c>"accessKey"</c>.
    /// </summary>
    public string AccessKeyId { get; set; } = "accessKey";

    /// <summary>
    /// Gets or sets the AWS secret access key used by LocalStack sessions.
    /// Default: <c>"secretKey"</c>.
    /// </summary>
    public string SecretAccessKey { get; set; } = "secretKey";

    /// <summary>
    /// Gets or sets the AWS session token used by LocalStack sessions.
    /// Defaults to <see langword="null"/>.
    /// </summary>
    public string? SessionToken { get; set; }

    /// <summary>
    /// Gets or sets the connection style every auto-wired workload gets unless it selects its own with
    /// <c>WithAwsConnectionStyle</c>. Defaults to <see langword="null"/>: .NET projects get
    /// <see cref="AwsConnectionStyle.LocalStackClient"/> and every other workload gets <see cref="AwsConnectionStyle.AwsSdk"/>.
    /// </summary>
    public AwsConnectionStyle? ConnectionStyle { get; set; }

    /// <summary>
    /// Gets or sets whether the dashboard shows a row for each AWS service that holds something, and asks the emulator for it
    /// every few seconds. Defaults to <see langword="true"/>. The command "List resources" is there in both cases.
    /// </summary>
    public bool ShowResources { get; set; } = true;
}
