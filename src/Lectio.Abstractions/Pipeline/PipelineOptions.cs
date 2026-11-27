namespace Lectio.Abstractions;

/// <summary>
/// Execution options for <see cref="ILectioPipeline"/> end-to-end document processing.
/// </summary>
public sealed record PipelineOptions
{
    /// <summary>
    /// Optional chunking configuration forwarded to <see cref="IDocumentChunker"/>.
    /// </summary>
    public ChunkOptions? ChunkOptions { get; init; }

    /// <summary>
    /// Optional override controlling whether vision enrichment runs; when <see langword="null"/>,
    /// <see cref="ParseRequest.EnableVision"/> is honored.
    /// </summary>
    public bool? EnableVision { get; init; }
}
