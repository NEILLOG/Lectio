namespace Lectio.Abstractions;

/// <summary>
/// Supplemental context passed to <see cref="IVisionExtractor"/> to improve extraction accuracy and prompt construction.
/// </summary>
public sealed record VisionContext
{
    /// <summary>
    /// Original document file name for contextual grounding.
    /// </summary>
    public string? FileName { get; init; }

    /// <summary>
    /// MIME type of the supplied image bytes (e.g. <c>image/png</c>, <c>image/jpeg</c>).
    /// </summary>
    public string? MimeType { get; init; }

    /// <summary>
    /// One-based page number when analyzing a document page.
    /// </summary>
    public int? PageNumber { get; init; }

    /// <summary>
    /// One-based slide number when analyzing a presentation slide.
    /// </summary>
    public int? SlideNumber { get; init; }

    /// <summary>
    /// Worksheet name when analyzing a spreadsheet chart or image.
    /// </summary>
    public string? SheetName { get; init; }

    /// <summary>
    /// Optional surrounding text, caption, or slide notes extracted by the text parser.
    /// </summary>
    public string? SurroundingText { get; init; }

    /// <summary>
    /// Hierarchical heading path where the image appears.
    /// </summary>
    public IReadOnlyList<string>? HeadingPath { get; init; }

    /// <summary>
    /// Optional per-request prompt override for the vision model.
    /// </summary>
    public string? CustomPrompt { get; init; }
}
