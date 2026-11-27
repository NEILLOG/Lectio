using System.Text.Json.Serialization;

namespace Lectio.Abstractions;

/// <summary>
/// Represents a logical unit within a <see cref="ParsedDocument"/>, such as a heading section,
/// PDF page, PowerPoint slide, or Excel worksheet.
/// </summary>
public sealed record DocumentSection
{
    /// <summary>
    /// Optional section, slide, or worksheet title.
    /// </summary>
    public string? Title { get; init; }

    /// <summary>
    /// Hierarchical heading path leading to this section (from outermost heading to innermost).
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
    /// Ordered content blocks belonging to this section.
    /// </summary>
    public IReadOnlyList<DocumentBlock> Blocks { get; init; } = [];

    /// <summary>
    /// Optional speaker notes extracted from a presentation slide.
    /// </summary>
    public string? SpeakerNotes { get; init; }

    /// <summary>
    /// Indicates whether this section (e.g. a scanned PDF page or visual slide) should be sent to
    /// <see cref="IVisionExtractor"/> when vision enrichment is enabled.
    /// </summary>
    public bool NeedsVisionFallback { get; init; }

    /// <summary>
    /// Optional parser-computed text density metric used to detect scanned or image-heavy pages.
    /// </summary>
    public double? TextDensity { get; init; }

    /// <summary>
    /// Preferred vision task type when rendering and analyzing <see cref="PageImageProvider"/>.
    /// </summary>
    public VisionTaskType? VisionTaskType { get; init; }

    /// <summary>
    /// Textual Markdown or semantic description populated by <see cref="IVisionExtractor"/> during pipeline execution.
    /// </summary>
    public string? VisionDescription { get; init; }

    /// <summary>
    /// MIME type of the image returned by <see cref="PageImageProvider"/> (typically <c>image/png</c>).
    /// </summary>
    public string? PageImageMimeType { get; init; }

    /// <summary>
    /// Optional deferred renderer that produces encoded image bytes for this page or slide only when invoked,
    /// avoiding rendering overhead when vision enrichment is disabled.
    /// </summary>
    [JsonIgnore]
    public Func<CancellationToken, ValueTask<ReadOnlyMemory<byte>>>? PageImageProvider { get; init; }
}
