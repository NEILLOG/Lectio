namespace Lectio.Abstractions;

/// <summary>
/// Combined output of <see cref="ILectioPipeline.ProcessAsync"/> containing both the enriched
/// <see cref="ParsedDocument"/> and the generated <see cref="DocumentChunk"/> collection.
/// </summary>
public sealed record PipelineResult
{
    /// <summary>
    /// The parsed (and optionally vision-enriched) intermediate document.
    /// </summary>
    public required ParsedDocument Document { get; init; }

    /// <summary>
    /// Ordered chunks produced from <see cref="Document"/>.
    /// </summary>
    public IReadOnlyList<DocumentChunk> Chunks { get; init; } = [];
}
