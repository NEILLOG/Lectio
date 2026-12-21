namespace Lectio.Rag.Abstractions;

/// <summary>
/// Lightweight description of a stored section without its content, returned by
/// <see cref="IDocumentStore.ListSectionsAsync"/>.
/// </summary>
public sealed record StoredSectionSummary
{
    /// <summary>
    /// Zero-based sequential index of the section within the document; pass it to
    /// <see cref="IDocumentStore.GetSectionByIndexAsync"/> to load the content.
    /// </summary>
    public required int SectionIndex { get; init; }

    /// <summary>
    /// Unified lookup key accepted by <see cref="IDocumentStore.GetSectionAsync"/>.
    /// </summary>
    public required string PageOrSheetKey { get; init; }

    /// <summary>
    /// Optional section, slide, or worksheet title.
    /// </summary>
    public string? Title { get; init; }

    /// <summary>
    /// Hierarchical heading path leading to the section.
    /// </summary>
    public IReadOnlyList<string> HeadingPath { get; init; } = [];

    /// <summary>
    /// One-based page number when the source format is paginated.
    /// </summary>
    public int? PageNumber { get; init; }

    /// <summary>
    /// One-based slide number when the source format is a presentation.
    /// </summary>
    public int? SlideNumber { get; init; }

    /// <summary>
    /// Worksheet name when the source format is a spreadsheet.
    /// </summary>
    public string? SheetName { get; init; }

    /// <summary>
    /// Length of the stored <see cref="StoredSectionRecord.Content"/> in characters. Database-backed stores report the
    /// provider's character count, which can differ from <see cref="string.Length"/> for characters outside the BMP.
    /// </summary>
    public required int ContentLength { get; init; }
}
