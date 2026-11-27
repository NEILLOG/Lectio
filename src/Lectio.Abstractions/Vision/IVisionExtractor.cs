namespace Lectio.Abstractions;

/// <summary>
/// Contract for vision-language model (VLM) or OCR adapters that extract structured text and semantic descriptions from images.
/// </summary>
public interface IVisionExtractor
{
    /// <summary>
    /// Extracts Markdown, OCR text, or semantic descriptions from an encoded image payload.
    /// </summary>
    /// <param name="imageBytes">Encoded raster image bytes (e.g. PNG or JPEG).</param>
    /// <param name="taskType">Semantic extraction task guiding prompt selection.</param>
    /// <param name="context">Optional provenance and image format context.</param>
    /// <param name="cancellationToken">Token used to cancel the asynchronous vision request.</param>
    /// <returns>The extracted textual content and optional telemetry metadata.</returns>
    Task<VisionResult> ExtractAsync(
        ReadOnlyMemory<byte> imageBytes,
        VisionTaskType taskType,
        VisionContext? context = null,
        CancellationToken cancellationToken = default);
}
