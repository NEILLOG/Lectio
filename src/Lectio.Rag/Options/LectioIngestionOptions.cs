using Lectio.Rag.Abstractions;

namespace Lectio.Rag;

/// <summary>
/// Configuration options controlling how <see cref="LectioIngestionPipeline"/> splits embedding work
/// when the caller asks for progress. Without a progress receiver all chunks are sent in a single call.
/// </summary>
public sealed class LectioIngestionOptions
{
    /// <summary>
    /// Number of chunks embedded per call, and therefore per <see cref="IngestionProgress"/> notification,
    /// when progress is requested. Defaults to <c>32</c>.
    /// </summary>
    public int ProgressBatchSize { get; set; } = 32;

    /// <summary>
    /// Maximum number of embedding calls in flight for one document when progress is requested. Defaults to <c>4</c>.
    /// </summary>
    public int ProgressConcurrency { get; set; } = 4;

    internal void Validate()
    {
        if (ProgressBatchSize < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(ProgressBatchSize),
                ProgressBatchSize,
                "ProgressBatchSize must be at least 1.");
        }

        if (ProgressConcurrency < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(ProgressConcurrency),
                ProgressConcurrency,
                "ProgressConcurrency must be at least 1.");
        }
    }
}
