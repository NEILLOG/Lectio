using Lectio.Abstractions;

namespace Lectio.Rag.Abstractions;

/// <summary>
/// Progress notification emitted by <see cref="IIngestionPipeline"/> during document ingestion.
/// </summary>
public sealed record IngestionProgress
{
    /// <summary>
    /// Identifier of the document being ingested.
    /// </summary>
    public required string DocumentId { get; init; }

    /// <summary>
    /// Current ingestion stage, from <see cref="LectioStage.Reading"/> to <see cref="LectioStage.Completed"/>.
    /// </summary>
    public required LectioStage Stage { get; init; }

    /// <summary>
    /// Estimated overall completion from 0 to 100. Never decreases within one ingestion.
    /// </summary>
    public required double Percent { get; init; }

    /// <summary>
    /// Number of units finished in the current stage (e.g. embedded chunks), when countable.
    /// </summary>
    public int? Processed { get; init; }

    /// <summary>
    /// Total number of units in the current stage, when known.
    /// </summary>
    public int? Total { get; init; }
}
