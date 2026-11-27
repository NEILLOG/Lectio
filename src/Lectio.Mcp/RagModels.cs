using System.Collections.Immutable;
using Lectio.Abstractions;

namespace Lectio.Mcp;

/// <summary>
/// Input parameters for executing a RAG search via <see cref="IRagQueryProvider"/>.
/// </summary>
public sealed record RagSearchRequest
{
    /// <summary>
    /// Natural language search query or keywords.
    /// </summary>
    public required string Query { get; init; }

    /// <summary>
    /// Optional identifier restricting the search to a specific knowledge base.
    /// </summary>
    public string? KnowledgeBaseId { get; init; }

    /// <summary>
    /// Maximum number of hits to return. Defaults to <c>5</c>.
    /// </summary>
    public int TopK { get; init; } = 5;

    /// <summary>
    /// Optional minimum relevance score threshold.
    /// </summary>
    public double? MinScore { get; init; }

    /// <summary>
    /// Optional metadata filter key-value pairs.
    /// </summary>
    public IReadOnlyDictionary<string, string>? Filters { get; init; }
}

/// <summary>
/// Result payload returned by <see cref="IRagQueryProvider.SearchAsync"/>.
/// </summary>
public sealed record RagSearchResult
{
    /// <summary>
    /// Query string that produced this search result.
    /// </summary>
    public required string Query { get; init; }

    /// <summary>
    /// Total number of matching hits before or after truncation as reported by the provider.
    /// </summary>
    public required int TotalCount { get; init; }

    /// <summary>
    /// Ordered list of retrieved chunk hits.
    /// </summary>
    public IReadOnlyList<RagSearchHit> Hits { get; init; } = [];
}

/// <summary>
/// Represents an individual retrieved chunk hit from a knowledge base search.
/// </summary>
public sealed record RagSearchHit
{
    /// <summary>
    /// Unique identifier of the source document.
    /// </summary>
    public required string DocumentId { get; init; }

    /// <summary>
    /// Original file name of the source document.
    /// </summary>
    public required string FileName { get; init; }

    /// <summary>
    /// Relevance score assigned by the retrieval backend.
    /// </summary>
    public required double Score { get; init; }

    /// <summary>
    /// Retrieved chunk text content.
    /// </summary>
    public required string Content { get; init; }

    /// <summary>
    /// Optional breadcrumb context header associated with the chunk.
    /// </summary>
    public string? ContextHeader { get; init; }

    /// <summary>
    /// Optional structured provenance metadata from <see cref="Lectio.Abstractions"/>.
    /// </summary>
    public ChunkSourceMetadata? Source { get; init; }
}

/// <summary>
/// Full detail for a specific page or worksheet section of an indexed document.
/// </summary>
public sealed record DocumentSectionDetail
{
    /// <summary>
    /// Unique identifier of the document.
    /// </summary>
    public required string DocumentId { get; init; }

    /// <summary>
    /// Original file name of the document.
    /// </summary>
    public required string FileName { get; init; }

    /// <summary>
    /// Requested page number or worksheet name.
    /// </summary>
    public required string PageOrSheet { get; init; }

    /// <summary>
    /// Optional section or document title.
    /// </summary>
    public string? Title { get; init; }

    /// <summary>
    /// Full textual or Markdown content of the requested section.
    /// </summary>
    public required string Content { get; init; }

    /// <summary>
    /// Hierarchical heading path leading to this section.
    /// </summary>
    public IReadOnlyList<string> HeadingPath { get; init; } = [];

    /// <summary>
    /// Additional immutable metadata entries associated with the section.
    /// </summary>
    public IReadOnlyDictionary<string, string> Metadata { get; init; } = ImmutableDictionary<string, string>.Empty;
}

/// <summary>
/// Structured response returned by the <c>get_document_detail</c> MCP tool.
/// </summary>
public sealed record DocumentDetailLookupResult
{
    /// <summary>
    /// Indicates whether the requested document section was found.
    /// </summary>
    public required bool Found { get; init; }

    /// <summary>
    /// Requested document identifier.
    /// </summary>
    public required string DocumentId { get; init; }

    /// <summary>
    /// Requested page number or worksheet name.
    /// </summary>
    public required string PageOrSheet { get; init; }

    /// <summary>
    /// Retrieved section detail when <see cref="Found"/> is <see langword="true"/>.
    /// </summary>
    public DocumentSectionDetail? Detail { get; init; }

    /// <summary>
    /// Human-readable status message when the section cannot be found.
    /// </summary>
    public string? Message { get; init; }
}

/// <summary>
/// Descriptive metadata for a queryable knowledge base.
/// </summary>
public sealed record KnowledgeBaseInfo
{
    /// <summary>
    /// Unique identifier of the knowledge base.
    /// </summary>
    public required string Id { get; init; }

    /// <summary>
    /// Display name of the knowledge base.
    /// </summary>
    public required string Name { get; init; }

    /// <summary>
    /// Optional description of the knowledge base contents and purpose.
    /// </summary>
    public string? Description { get; init; }

    /// <summary>
    /// Number of indexed documents in the knowledge base.
    /// </summary>
    public required int DocumentCount { get; init; }

    /// <summary>
    /// Optional timestamp of the most recent update.
    /// </summary>
    public DateTimeOffset? UpdatedAt { get; init; }
}
