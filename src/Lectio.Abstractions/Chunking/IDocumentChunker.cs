namespace Lectio.Abstractions;

/// <summary>
/// Contract for structure-aware document chunkers that segment a <see cref="ParsedDocument"/> into <see cref="DocumentChunk"/> items.
/// </summary>
public interface IDocumentChunker
{
    /// <summary>
    /// Segments a parsed document into ordered, retrieval-ready chunks using format-specific strategies.
    /// </summary>
    /// <param name="document">The parsed document intermediate model.</param>
    /// <param name="options">Optional chunking parameters; defaults are used when <see langword="null"/>.</param>
    /// <returns>An ordered read-only list of chunks.</returns>
    IReadOnlyList<DocumentChunk> Chunk(ParsedDocument document, ChunkOptions? options = null);
}
