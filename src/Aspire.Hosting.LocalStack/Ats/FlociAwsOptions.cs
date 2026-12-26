namespace Aspire.Hosting.LocalStack.Ats;

/// <summary>Options for Floci AWS in polyglot AppHosts. Omitted values keep the bound AppHost configuration.</summary>
[AspireDto]
internal sealed class FlociAwsOptions
{
    /// <summary>Gets whether Floci AWS is enabled.</summary>
    public bool? Enabled { get; init; }

    /// <summary>Gets the AWS region used by Floci sessions.</summary>
    public string? Region { get; init; }

    /// <summary>Gets the AWS access key ID used by Floci sessions.</summary>
    public string? AccessKeyId { get; init; }

    /// <summary>Gets the AWS secret access key used by Floci sessions.</summary>
    public string? SecretAccessKey { get; init; }

    /// <summary>Gets the AWS session token used by Floci sessions.</summary>
    public string? SessionToken { get; init; }

    /// <summary>Gets the default connection style for auto-wired workloads.</summary>
    public AwsConnectionStyle? ConnectionStyle { get; init; }

    /// <summary>Gets whether the dashboard shows a row for each AWS service that holds something.</summary>
    public bool? ShowResources { get; init; }
}
