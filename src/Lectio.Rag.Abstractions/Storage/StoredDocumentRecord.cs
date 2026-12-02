using System.Collections.Frozen;
using Lectio.Abstractions;

namespace Lectio.Rag.Abstractions;

/// <summary>
/// Persistent metadata record describing an ingested document stored in <see cref="IDocumentStore"/>.
/// </summary>
public sealed record StoredDocumentRecord
{
    /// <summary>
    /// Unique identifier of the document.
    /// </summary>
    public required string DocumentId { get; init; }

    /// <summary>
    /// Identifier of the knowledge base that owns this document.
    /// </summary>
    public required string KnowledgeBaseId { get; init; }

    /// <summary>
    /// Original file name (including extension) of the document.
    /// </summary>
    public required string FileName { get; init; }

    /// <summary>
    /// Normalized lowercase file extension including leading dot (e.g. <c>.pdf</c>).
    /// </summary>
    public required string FileExtension { get; init; }

    /// <summary>
    /// Normalized document category from <see cref="ParsedDocument.DocumentKind"/>.
    /// </summary>
    public required DocumentKind DocumentKind { get; init; }

    /// <summary>
    /// Optional content digest (e.g. SHA-256 hex) used for deduplication or change detection.
    /// </summary>
    public string? ContentHash { get; init; }

    /// <summary>
    /// Total number of vector chunks indexed for this document.
    /// </summary>
    public required int ChunkCount { get; init; }

    /// <summary>
    /// UTC timestamp when the document record was first created.
    /// </summary>
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;

    /// <summary>
    /// UTC timestamp when the document record was most recently updated.
    /// </summary>
    public DateTimeOffset UpdatedAt { get; init; } = DateTimeOffset.UtcNow;

    /// <summary>
    /// Document-level metadata pairs associated with the ingested document.
    /// </summary>
    public IReadOnlyDictionary<string, string> Metadata { get; init; } = FrozenDictionary<string, string>.Empty;

    /// <summary>
    /// Non-fatal diagnostics collected during parsing, vision enrichment, or ingestion.
    /// </summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];
}
