namespace Lectio.Abstractions;

/// <summary>
/// Progress notification emitted by <see cref="ILectioPipeline"/> while parsing and chunking a document.
/// </summary>
public sealed record PipelineProgress
{
    /// <summary>
    /// Current stage; either <see cref="LectioStage.Parsing"/> or <see cref="LectioStage.Chunking"/>.
    /// </summary>
    public required LectioStage Stage { get; init; }

    /// <summary>
    /// Estimated completion of the parse-and-chunk run, from 0 to 100. Never decreases within one run.
    /// </summary>
    public required double Percent { get; init; }

    /// <summary>
    /// Number of units finished in the current stage (e.g. vision requests or chunks), when countable.
    /// </summary>
    public int? Processed { get; init; }

    /// <summary>
    /// Total number of units in the current stage, when known.
    /// </summary>
    public int? Total { get; init; }
}
