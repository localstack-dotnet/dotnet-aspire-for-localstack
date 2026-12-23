namespace LocalStack.Lambda.Frontend;

/// <summary>The names in the picture of the pipeline and in the details of a row.</summary>
internal sealed record PageNames
{
    public required string Description { get; init; }
    public required PipelineNode Entry { get; init; }
    public required PipelineNode Shortener { get; init; }
    public required PipelineNode Redirector { get; init; }
    public required PipelineNode Links { get; init; }
    public required PipelineNode QrGenerator { get; init; }
    public required PipelineNode Images { get; init; }
    public required PipelineNode Queue { get; init; }
    public required PipelineNode Analyzer { get; init; }
    public required PipelineNode Analytics { get; init; }

    /// <summary>What starts the QR generator.</summary>
    public required string QrTrigger { get; init; }

    /// <summary>True when the table of the links starts the QR generator, false when the shortener does.</summary>
    public required bool QrTriggerComesFromLinks { get; init; }

    public required string RawLink { get; init; }
    public required string RawAnalyticsEvent { get; init; }
}

internal sealed record PipelineNode(string Label, string? Detail = null);
