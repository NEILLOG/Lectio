using System.Text.Json.Serialization;

namespace Lectio.Abstractions;

/// <summary>
/// Specifies the semantic vision-language task to perform on an image or rendered page.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<VisionTaskType>))]
public enum VisionTaskType
{
    /// <summary>
    /// Transcribe a scanned or layout-heavy PDF page into clean Markdown and HTML tables.
    /// </summary>
    PdfPageToMarkdown = 0,

    /// <summary>
    /// Describe diagrams, architecture flows, and visual relationships on a presentation slide.
    /// </summary>
    SlideDiagramDescribe = 1,

    /// <summary>
    /// Summarize axes, key figures, and trends shown in a chart or graph.
    /// </summary>
    ChartSummary = 2,

    /// <summary>
    /// Extract visible text (OCR) and briefly describe a general raster image.
    /// </summary>
    GeneralImageOcr = 3,
}
