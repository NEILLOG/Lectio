using System.Collections.Frozen;
using System.Text.Json;
using Lectio.Abstractions;
using Microsoft.Extensions.VectorData;

namespace Lectio.Rag.Abstractions;

/// <summary>
/// Standardized vector store record representing an embedded <see cref="DocumentChunk"/>
/// for use with <see cref="VectorStoreCollection{TKey, TRecord}"/>.
/// </summary>
/// <remarks>
/// <para>
/// The <see cref="Vector"/> property intentionally omits <see cref="VectorStoreVectorAttribute"/>
/// so vector dimensions, distance function, and index kind can be configured dynamically per embedding model
/// via <see cref="CreateCollectionDefinition"/>.
/// </para>
/// <para>
/// Implemented as a mutable POCO with a parameterless constructor to satisfy serialization and
/// reflection requirements across <see cref="Microsoft.Extensions.VectorData"/> connectors.
/// </para>
/// </remarks>
public sealed class LectioVectorRecord
{
    /// <summary>
    /// Gets or sets the unique vector record key in <c>{DocumentId}:{ChunkIndex}</c> format.
    /// </summary>
    [VectorStoreKey]
    public string Id { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the identifier of the source document.
    /// </summary>
    [VectorStoreData(IsIndexed = true)]
    public string DocumentId { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the identifier of the knowledge base containing the document.
    /// </summary>
    [VectorStoreData(IsIndexed = true)]
    public string KnowledgeBaseId { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the original file name of the source document.
    /// </summary>
    [VectorStoreData(IsIndexed = true)]
    public string FileName { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the normalized <see cref="Lectio.Abstractions.DocumentKind"/> name of the source document.
    /// </summary>
    [VectorStoreData(IsIndexed = true)]
    public string DocumentKind { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the zero-based sequential chunk index within the source document.
    /// </summary>
    [VectorStoreData(IsIndexed = true)]
    public int ChunkIndex { get; set; }

    /// <summary>
    /// Gets or sets the one-based page number where this chunk originated, when applicable.
    /// </summary>
    [VectorStoreData(IsIndexed = true)]
    public int? PageNumber { get; set; }

    /// <summary>
    /// Gets or sets the one-based slide number where this chunk originated, when applicable.
    /// </summary>
    [VectorStoreData(IsIndexed = true)]
    public int? SlideNumber { get; set; }

    /// <summary>
    /// Gets or sets the worksheet name where this chunk originated, when applicable.
    /// </summary>
    [VectorStoreData(IsIndexed = true)]
    public string? SheetName { get; set; }

    /// <summary>
    /// Gets or sets the chunk text content indexed for full-text and hybrid search.
    /// </summary>
    [VectorStoreData(IsFullTextIndexed = true)]
    public string Content { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the optional human-readable breadcrumb context header for the chunk.
    /// </summary>
    [VectorStoreData]
    public string? ContextHeader { get; set; }

    /// <summary>
    /// Gets or sets the hierarchical heading path inherited by this chunk.
    /// </summary>
    [VectorStoreData]
    public string[] HeadingPath { get; set; } = [];

    /// <summary>
    /// Gets or sets the one-based inclusive starting row index for split tabular chunks.
    /// </summary>
    [VectorStoreData]
    public int? RowStart { get; set; }

    /// <summary>
    /// Gets or sets the one-based inclusive ending row index for split tabular chunks.
    /// </summary>
    [VectorStoreData]
    public int? RowEnd { get; set; }

    /// <summary>
    /// Gets or sets the estimated token count of <see cref="Content"/>.
    /// </summary>
    [VectorStoreData]
    public int EstimatedTokens { get; set; }

    /// <summary>
    /// Gets or sets optional caller-supplied metadata serialized as a JSON object string.
    /// </summary>
    [VectorStoreData]
    public string? MetadataJson { get; set; }

    /// <summary>
    /// Gets or sets the zero-based index of the source section (see <see cref="ChunkSourceMetadata.SectionIndex"/>),
    /// usable with <see cref="IDocumentStore.GetSectionByIndexAsync"/>. <see langword="null"/> for records written
    /// before 0.2.1 or by chunkers that do not report it.
    /// </summary>
    [VectorStoreData]
    public int? SectionIndex { get; set; }

    /// <summary>
    /// Gets or sets the embedding vector for <see cref="Content"/>.
    /// </summary>
    public ReadOnlyMemory<float> Vector { get; set; }

    /// <summary>
    /// Formats the canonical vector record key for a document chunk.
    /// </summary>
    /// <param name="documentId">Unique identifier of the source document.</param>
    /// <param name="chunkIndex">Zero-based chunk index within the document.</param>
    /// <returns>The formatted key string in <c>{documentId}:{chunkIndex}</c> format.</returns>
    public static string FormatRecordId(string documentId, int chunkIndex)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(documentId);
        ArgumentOutOfRangeException.ThrowIfNegative(chunkIndex);

        return $"{documentId}:{chunkIndex}";
    }

    /// <summary>
    /// Creates a complete <see cref="VectorStoreCollectionDefinition"/> for <see cref="LectioVectorRecord"/>
    /// with dynamically configured embedding dimensions and optional distance/index settings.
    /// </summary>
    /// <param name="dimensions">Number of dimensions produced by the active embedding model.</param>
    /// <param name="distanceFunction">
    /// Optional distance function name from <see cref="DistanceFunction"/>; when <see langword="null"/>,
    /// the vector store connector uses its default.
    /// </param>
    /// <param name="indexKind">
    /// Optional index kind name from <see cref="IndexKind"/>; when <see langword="null"/>,
    /// the vector store connector uses its default.
    /// </param>
    /// <returns>A schema definition compatible with <see cref="VectorStore.GetCollection{TKey, TRecord}"/>.</returns>
    public static VectorStoreCollectionDefinition CreateCollectionDefinition(
        int dimensions,
        string? distanceFunction = null,
        string? indexKind = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(dimensions);

        return new VectorStoreCollectionDefinition
        {
            Properties =
            [
                new VectorStoreKeyProperty(nameof(Id), typeof(string)),
                new VectorStoreDataProperty(nameof(DocumentId), typeof(string)) { IsIndexed = true },
                new VectorStoreDataProperty(nameof(KnowledgeBaseId), typeof(string)) { IsIndexed = true },
                new VectorStoreDataProperty(nameof(FileName), typeof(string)) { IsIndexed = true },
                new VectorStoreDataProperty(nameof(DocumentKind), typeof(string)) { IsIndexed = true },
                new VectorStoreDataProperty(nameof(ChunkIndex), typeof(int)) { IsIndexed = true },
                new VectorStoreDataProperty(nameof(PageNumber), typeof(int?)) { IsIndexed = true },
                new VectorStoreDataProperty(nameof(SlideNumber), typeof(int?)) { IsIndexed = true },
                new VectorStoreDataProperty(nameof(SheetName), typeof(string)) { IsIndexed = true },
                new VectorStoreDataProperty(nameof(Content), typeof(string)) { IsFullTextIndexed = true },
                new VectorStoreDataProperty(nameof(ContextHeader), typeof(string)),
                new VectorStoreDataProperty(nameof(HeadingPath), typeof(string[])),
                new VectorStoreDataProperty(nameof(RowStart), typeof(int?)),
                new VectorStoreDataProperty(nameof(RowEnd), typeof(int?)),
                new VectorStoreDataProperty(nameof(EstimatedTokens), typeof(int)),
                new VectorStoreDataProperty(nameof(MetadataJson), typeof(string)),
                new VectorStoreDataProperty(nameof(SectionIndex), typeof(int?)),
                new VectorStoreVectorProperty(nameof(Vector), typeof(ReadOnlyMemory<float>), dimensions)
                {
                    DistanceFunction = distanceFunction,
                    IndexKind = indexKind,
                },
            ],
        };
    }

    /// <summary>
    /// Creates a <see cref="LectioVectorRecord"/> from a <see cref="DocumentChunk"/> and its embedding vector.
    /// </summary>
    /// <param name="chunk">Source document chunk emitted by <see cref="IDocumentChunker"/>.</param>
    /// <param name="documentId">Unique identifier of the source document.</param>
    /// <param name="knowledgeBaseId">Identifier of the target knowledge base.</param>
    /// <param name="vector">Precomputed embedding vector for the chunk content.</param>
    /// <param name="metadata">Optional custom metadata pairs to serialize into <see cref="MetadataJson"/>.</param>
    /// <returns>A populated <see cref="LectioVectorRecord"/> preserving full chunk provenance.</returns>
    public static LectioVectorRecord FromChunk(
        DocumentChunk chunk,
        string documentId,
        string knowledgeBaseId,
        ReadOnlyMemory<float> vector = default,
        IReadOnlyDictionary<string, string>? metadata = null)
    {
        ArgumentNullException.ThrowIfNull(chunk);
        ArgumentNullException.ThrowIfNull(chunk.Source);
        ArgumentException.ThrowIfNullOrWhiteSpace(documentId);
        ArgumentException.ThrowIfNullOrWhiteSpace(knowledgeBaseId);

        return new LectioVectorRecord
        {
            Id = FormatRecordId(documentId, chunk.Index),
            DocumentId = documentId,
            KnowledgeBaseId = knowledgeBaseId,
            FileName = chunk.Source.FileName,
            DocumentKind = chunk.Source.DocumentKind.ToString(),
            ChunkIndex = chunk.Index,
            PageNumber = chunk.Source.PageNumber,
            SlideNumber = chunk.Source.SlideNumber,
            SheetName = chunk.Source.SheetName,
            Content = chunk.Content,
            ContextHeader = chunk.ContextHeader,
            HeadingPath = chunk.Source.HeadingPath is { Count: > 0 } ? [.. chunk.Source.HeadingPath] : [],
            RowStart = chunk.Source.RowStart,
            RowEnd = chunk.Source.RowEnd,
            EstimatedTokens = chunk.EstimatedTokens,
            MetadataJson = metadata is { Count: > 0 } ? JsonSerializer.Serialize(metadata) : null,
            SectionIndex = chunk.Source.SectionIndex,
            Vector = vector,
        };
    }

    /// <summary>
    /// Reconstructs <see cref="ChunkSourceMetadata"/> from this record's provenance fields.
    /// </summary>
    /// <returns>A <see cref="ChunkSourceMetadata"/> instance matching the original chunk provenance.</returns>
    public ChunkSourceMetadata ToChunkSourceMetadata()
    {
        var parsedKind = Enum.TryParse<Lectio.Abstractions.DocumentKind>(DocumentKind, ignoreCase: true, out var kind)
            ? kind
            : Lectio.Abstractions.DocumentKind.Unknown;

        return new ChunkSourceMetadata
        {
            FileName = FileName ?? string.Empty,
            DocumentKind = parsedKind,
            PageNumber = PageNumber,
            SlideNumber = SlideNumber,
            SheetName = SheetName,
            RowStart = RowStart,
            RowEnd = RowEnd,
            HeadingPath = HeadingPath is { Length: > 0 } ? HeadingPath : [],
            SectionIndex = SectionIndex,
        };
    }

    /// <summary>
    /// Reconstructs a <see cref="DocumentChunk"/> from this vector record.
    /// </summary>
    /// <returns>A <see cref="DocumentChunk"/> preserving text, context header, token estimate, and provenance.</returns>
    public DocumentChunk ToDocumentChunk() => new()
    {
        Index = ChunkIndex,
        Content = Content ?? string.Empty,
        ContextHeader = ContextHeader,
        EstimatedTokens = EstimatedTokens,
        Source = ToChunkSourceMetadata(),
    };

    /// <summary>
    /// Deserializes <see cref="MetadataJson"/> into an immutable string dictionary.
    /// </summary>
    /// <returns>
    /// The parsed metadata pairs, or an empty dictionary when <see cref="MetadataJson"/> is null or empty.
    /// </returns>
    public IReadOnlyDictionary<string, string> GetMetadata()
    {
        if (string.IsNullOrWhiteSpace(MetadataJson))
        {
            return FrozenDictionary<string, string>.Empty;
        }

        var parsed = JsonSerializer.Deserialize<Dictionary<string, string>>(MetadataJson);
        return parsed is { Count: > 0 }
            ? parsed.ToFrozenDictionary(StringComparer.Ordinal)
            : FrozenDictionary<string, string>.Empty;
    }
}
