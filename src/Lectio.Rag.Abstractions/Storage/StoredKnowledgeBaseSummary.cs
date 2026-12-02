namespace Lectio.Rag.Abstractions;

/// <summary>
/// Aggregate metadata summary describing a knowledge base tracked by <see cref="IDocumentStore"/>.
/// </summary>
public sealed record StoredKnowledgeBaseSummary
{
    /// <summary>
    /// Unique identifier of the knowledge base.
    /// </summary>
    public required string Id { get; init; }

    /// <summary>
    /// Human-readable display name of the knowledge base.
    /// </summary>
    public required string Name { get; init; }

    /// <summary>
    /// Optional description of the knowledge base contents and scope.
    /// </summary>
    public string? Description { get; init; }

    /// <summary>
    /// Number of active documents currently stored in the knowledge base.
    /// </summary>
    public required int DocumentCount { get; init; }

    /// <summary>
    /// Optional timestamp of the most recent document change in the knowledge base.
    /// </summary>
    public DateTimeOffset? UpdatedAt { get; init; }
}
