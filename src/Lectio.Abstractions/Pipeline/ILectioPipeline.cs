namespace Lectio.Abstractions;

/// <summary>
/// High-level orchestration entry point that selects the optimal <see cref="IDocumentParser"/>,
/// optionally enriches visual content via <see cref="IVisionExtractor"/>, and produces chunks via <see cref="IDocumentChunker"/>.
/// </summary>
public interface ILectioPipeline
{
    /// <summary>
    /// Parses, optionally enriches with vision models, and chunks the provided document stream.
    /// </summary>
    /// <param name="content">Readable stream containing the raw document bytes.</param>
    /// <param name="request">Parse request describing file name, constraints, and metadata.</param>
    /// <param name="options">Optional pipeline execution overrides for vision and chunking.</param>
    /// <param name="cancellationToken">Token used to cancel the asynchronous pipeline run.</param>
    /// <returns>A <see cref="PipelineResult"/> containing the enriched document and generated chunks.</returns>
    Task<PipelineResult> ProcessAsync(
        Stream content,
        ParseRequest request,
        PipelineOptions? options = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Parses (and enriches with vision if requested) the document stream without running chunking.
    /// </summary>
    /// <param name="content">Readable stream containing the raw document bytes.</param>
    /// <param name="request">Parse request describing file name, constraints, and metadata.</param>
    /// <param name="cancellationToken">Token used to cancel the asynchronous parse operation.</param>
    /// <returns>The parsed (and optionally vision-enriched) <see cref="ParsedDocument"/>.</returns>
    Task<ParsedDocument> ParseOnlyAsync(
        Stream content,
        ParseRequest request,
        CancellationToken cancellationToken = default);
}
