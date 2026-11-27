namespace Lectio.Abstractions;

/// <summary>
/// Provenance metadata linking a <see cref="DocumentChunk"/> back to its exact origin in the source document.
/// </summary>
public sealed record ChunkSourceMetadata
{
    /// <summary>
    /// Source document file name.
    /// </summary>
    public required string FileName { get; init; }

    /// <summary>
    /// Logical document category of the source document.
    /// </summary>
    public required DocumentKind DocumentKind { get; init; }

    /// <summary>
    /// One-based page number where this chunk originated, when applicable.
    /// </summary>
    public int? PageNumber { get; init; }

    /// <summary>
    /// One-based slide number where this chunk originated, when applicable.
    /// </summary>
    public int? SlideNumber { get; init; }

    /// <summary>
    /// Worksheet name where this chunk originated, when applicable.
    /// </summary>
    public string? SheetName { get; init; }

    /// <summary>
    /// One-based inclusive starting row index for tabular chunks split across rows.
    /// </summary>
    public int? RowStart { get; init; }

    /// <summary>
    /// One-based inclusive ending row index for tabular chunks split across rows.
    /// </summary>
    public int? RowEnd { get; init; }

    /// <summary>
    /// Hierarchical heading path inherited by this chunk.
    /// </summary>
    public IReadOnlyList<string> HeadingPath { get; init; } = [];
}
