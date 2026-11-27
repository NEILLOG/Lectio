using System.Text.Json.Serialization;

namespace Lectio.Abstractions;

/// <summary>
/// Represents an embedded image, standalone image file, or rendered chart block that may be enriched
/// by an <see cref="IVisionExtractor"/>.
/// </summary>
public sealed record ImageBlock : DocumentBlock
{
    /// <summary>
    /// MIME type of the image payload (e.g. <c>image/png</c>, <c>image/jpeg</c>).
    /// </summary>
    public string? MimeType { get; init; }

    /// <summary>
    /// Optional image caption or chart title extracted from the source document.
    /// </summary>
    public string? Caption { get; init; }

    /// <summary>
    /// Optional alternative text embedded in the source document.
    /// </summary>
    public string? AltText { get; init; }

    /// <summary>
    /// Optional deferred provider that yields encoded image bytes when invoked,
    /// avoiding eager memory allocation or chart rendering when vision is disabled.
    /// </summary>
    [JsonIgnore]
    public Func<CancellationToken, ValueTask<ReadOnlyMemory<byte>>>? ImageBytesProvider { get; init; }

    /// <summary>
    /// Indicates whether this image or chart should be analyzed by <see cref="IVisionExtractor"/>
    /// when vision enrichment is enabled.
    /// </summary>
    public bool RequiresVisionAnalysis { get; init; }

    /// <summary>
    /// Vision prompt task category to use when analyzing this image.
    /// </summary>
    public VisionTaskType VisionTaskType { get; init; } = VisionTaskType.GeneralImageOcr;

    /// <summary>
    /// Semantic description or OCR text populated by <see cref="IVisionExtractor"/> during pipeline execution.
    /// </summary>
    public string? VisionDescription { get; init; }
}
