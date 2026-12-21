namespace Lectio.Rag.EntityFrameworkCore;

/// <summary>
/// Persisted document header row. Mapped by <see cref="LectioModelBuilderExtensions.ApplyLectioDocumentStore"/>.
/// </summary>
public sealed class LectioDocumentEntity
{
    /// <summary>Gets or sets the unique document identifier (primary key, max 256 characters).</summary>
    public string DocumentId { get; set; } = string.Empty;

    /// <summary>Gets or sets the owning knowledge base identifier (indexed, max 256 characters).</summary>
    public string KnowledgeBaseId { get; set; } = string.Empty;

    /// <summary>Gets or sets the original file name.</summary>
    public string FileName { get; set; } = string.Empty;

    /// <summary>Gets or sets the normalized file extension including the leading dot.</summary>
    public string FileExtension { get; set; } = string.Empty;

    /// <summary>Gets or sets the numeric value of the document kind enumeration.</summary>
    public int DocumentKind { get; set; }

    /// <summary>Gets or sets the optional content digest.</summary>
    public string? ContentHash { get; set; }

    /// <summary>Gets or sets the number of indexed chunks.</summary>
    public int ChunkCount { get; set; }

    /// <summary>Gets or sets the creation time (UTC).</summary>
    public DateTime CreatedAtUtc { get; set; }

    /// <summary>Gets or sets the last update time (UTC).</summary>
    public DateTime UpdatedAtUtc { get; set; }

    /// <summary>Gets or sets the document metadata serialized as a JSON object string.</summary>
    public string MetadataJson { get; set; } = "{}";

    /// <summary>Gets or sets the warnings serialized as a JSON array string.</summary>
    public string WarningsJson { get; set; } = "[]";

    /// <summary>Gets or sets the sections of this document.</summary>
    public List<LectioSectionEntity> Sections { get; set; } = [];

    /// <summary>Gets or sets the vector chunk identifiers of this document.</summary>
    public List<LectioChunkEntity> Chunks { get; set; } = [];
}

/// <summary>
/// Persisted section row (page, slide, worksheet) of a document.
/// </summary>
public sealed class LectioSectionEntity
{
    /// <summary>Gets or sets the parent document identifier (part of the composite key).</summary>
    public string DocumentId { get; set; } = string.Empty;

    /// <summary>Gets or sets the zero-based section index (part of the composite key).</summary>
    public int SectionIndex { get; set; }

    /// <summary>Gets or sets the unified page or sheet lookup key.</summary>
    public string PageOrSheetKey { get; set; } = string.Empty;

    /// <summary>Gets or sets the optional section title.</summary>
    public string? Title { get; set; }

    /// <summary>Gets or sets the heading path serialized as a JSON array string.</summary>
    public string HeadingPathJson { get; set; } = "[]";

    /// <summary>Gets or sets the optional one-based page number.</summary>
    public int? PageNumber { get; set; }

    /// <summary>Gets or sets the optional one-based slide number.</summary>
    public int? SlideNumber { get; set; }

    /// <summary>Gets or sets the optional worksheet name.</summary>
    public string? SheetName { get; set; }

    /// <summary>Gets or sets the section content.</summary>
    public string Content { get; set; } = string.Empty;

    /// <summary>Gets or sets the section metadata serialized as a JSON object string.</summary>
    public string MetadataJson { get; set; } = "{}";

    /// <summary>Gets or sets the parent document.</summary>
    public LectioDocumentEntity? Document { get; set; }
}

/// <summary>
/// Persisted mapping from a document to one of its vector record keys.
/// </summary>
public sealed class LectioChunkEntity
{
    /// <summary>Gets or sets the parent document identifier (part of the composite key).</summary>
    public string DocumentId { get; set; } = string.Empty;

    /// <summary>Gets or sets the position of the key in the original ordered list (part of the composite key).</summary>
    public int Ordinal { get; set; }

    /// <summary>Gets or sets the vector record key (max 512 characters).</summary>
    public string ChunkId { get; set; } = string.Empty;

    /// <summary>Gets or sets the parent document.</summary>
    public LectioDocumentEntity? Document { get; set; }
}
