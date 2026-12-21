using Lectio.Abstractions;

namespace Lectio.Rag.Abstractions;

/// <summary>
/// Input parameters for ingesting a document stream into vector and metadata stores via <see cref="IIngestionPipeline"/>.
/// </summary>
public sealed record IngestionRequest
{
    /// <summary>
    /// Unique identifier assigned to the document across vector and metadata stores.
    /// </summary>
    public required string DocumentId { get; init; }

    /// <summary>
    /// Identifier of the target knowledge base for logical isolation. Defaults to <c>"default"</c>.
    /// </summary>
    public string KnowledgeBaseId { get; init; } = "default";

    /// <summary>
    /// Original file name including extension (used for parser format selection and provenance).
    /// </summary>
    public required string FileName { get; init; }

    /// <summary>
    /// Optional vector collection name overriding the pipeline's configured default collection.
    /// </summary>
    public string? CollectionName { get; init; }

    /// <summary>
    /// Indicates whether existing chunks and stored sections for <see cref="DocumentId"/> should be replaced.
    /// Defaults to <see langword="true"/>.
    /// </summary>
    public bool OverwriteExisting { get; init; } = true;

    /// <summary>
    /// Optional MIME content type hint forwarded to <see cref="ParseRequest.ContentType"/>.
    /// </summary>
    public string? ContentType { get; init; }

    /// <summary>
    /// Indicates whether vision enrichment should run when <see cref="PipelineOptions"/> does not override it.
    /// </summary>
    public bool EnableVision { get; init; }

    /// <summary>
    /// Optional maximum allowed file size in bytes forwarded to <see cref="ParseRequest.MaxFileSizeBytes"/>.
    /// </summary>
    public long? MaxFileSizeBytes { get; init; }

    /// <summary>
    /// Optional password for opening encrypted documents forwarded to <see cref="ParseRequest.Password"/>.
    /// </summary>
    public string? Password { get; init; }

    /// <summary>
    /// Indicates whether spreadsheet parsers should recalculate formulas before reading cell values. Defaults to <see langword="true"/>.
    /// </summary>
    public bool CalculateFormulas { get; init; } = true;

    /// <summary>
    /// Optional parsing, vision, and chunking execution options forwarded to <see cref="ILectioPipeline"/>.
    /// </summary>
    public PipelineOptions? PipelineOptions { get; init; }

    /// <summary>
    /// Optional caller-supplied metadata pairs stored on both the document record and emitted vector records.
    /// </summary>
    public IReadOnlyDictionary<string, string>? Metadata { get; init; }

    /// <summary>
    /// Optional extra embedding request properties forwarded through
    /// <see cref="Microsoft.Extensions.AI.EmbeddingGenerationOptions.AdditionalProperties"/>
    /// (e.g. <c>user</c> or <c>metadata</c> for usage attribution). When null or empty, requests are unchanged.
    /// </summary>
    public IReadOnlyDictionary<string, object?>? EmbeddingProperties { get; init; }
}
