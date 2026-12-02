using System.Collections.Frozen;

namespace Lectio.Rag.Abstractions;

/// <summary>
/// Persistent section record storing the full reconstructed Markdown content of a page, slide,
/// worksheet, or logical document section for drill-down retrieval via <see cref="IDocumentStore"/>.
/// </summary>
public sealed record StoredSectionRecord
{
    /// <summary>
    /// Unique identifier of the parent document.
    /// </summary>
    public required string DocumentId { get; init; }

    /// <summary>
    /// Zero-based sequential index of this section within the document.
    /// </summary>
    public required int SectionIndex { get; init; }

    /// <summary>
    /// Unified lookup key identifying a one-based page number (e.g. <c>"1"</c>), slide number,
    /// worksheet name (e.g. <c>"Revenue"</c>), or fallback section key.
    /// </summary>
    public required string PageOrSheetKey { get; init; }

    /// <summary>
    /// Optional section, slide, or worksheet title.
    /// </summary>
    public string? Title { get; init; }

    /// <summary>
    /// Hierarchical heading path leading to this section.
    /// </summary>
    public IReadOnlyList<string> HeadingPath { get; init; } = [];

    /// <summary>
    /// One-based page number when the source format is paginated (e.g. PDF).
    /// </summary>
    public int? PageNumber { get; init; }

    /// <summary>
    /// One-based slide number when the source format is a presentation (e.g. PowerPoint).
    /// </summary>
    public int? SlideNumber { get; init; }

    /// <summary>
    /// Worksheet name when the source format is a spreadsheet (e.g. Excel).
    /// </summary>
    public string? SheetName { get; init; }

    /// <summary>
    /// Full reconstructed Markdown or textual content of the section.
    /// </summary>
    public required string Content { get; init; }

    /// <summary>
    /// Additional metadata pairs associated with this section.
    /// </summary>
    public IReadOnlyDictionary<string, string> Metadata { get; init; } = FrozenDictionary<string, string>.Empty;
}
