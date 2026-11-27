namespace Lectio.Abstractions;

/// <summary>
/// Configures structure-aware chunking behavior for <see cref="IDocumentChunker"/>.
/// </summary>
public sealed record ChunkOptions
{
    /// <summary>
    /// Target maximum token budget per emitted chunk. Defaults to <c>512</c>.
    /// </summary>
    public int MaxTokens { get; init; } = 512;

    /// <summary>
    /// Target token overlap between adjacent prose chunks within the same section. Defaults to <c>64</c>.
    /// </summary>
    public int OverlapTokens { get; init; } = 64;

    /// <summary>
    /// Indicates whether split table chunks automatically re-inject table headers (and HTML <c>&lt;thead&gt;</c>). Defaults to <c>true</c>.
    /// </summary>
    public bool InjectTableHeaders { get; init; } = true;

    /// <summary>
    /// Indicates whether each presentation slide should be kept as a single chunk unless it exceeds the slide token limit. Defaults to <c>true</c>.
    /// </summary>
    public bool SlideAsSingleChunk { get; init; } = true;

    /// <summary>
    /// Indicates whether <see cref="DocumentChunk.ContextHeader"/> should be prepended to <see cref="DocumentChunk.Content"/>. Defaults to <c>true</c>.
    /// </summary>
    public bool IncludeContextHeader { get; init; } = true;

    /// <summary>
    /// Multiplier applied to <see cref="MaxTokens"/> when deciding whether a single slide must be split into multiple chunks. Defaults to <c>1.5</c>.
    /// </summary>
    public double SlideMaxTokenMultiplier { get; init; } = 1.5;
}
