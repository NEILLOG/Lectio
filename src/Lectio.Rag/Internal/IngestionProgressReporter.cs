using Lectio.Abstractions;
using Lectio.Rag.Abstractions;

using Microsoft.Extensions.Logging;

namespace Lectio.Rag;

/// <summary>
/// Serializes ingestion notifications, keeps stage and percentage from going backwards, and isolates
/// ingestion from a faulty receiver.
/// </summary>
internal sealed class IngestionProgressReporter : IProgress<PipelineProgress>
{
    private readonly IProgress<IngestionProgress> _progress;
    private readonly string _documentId;
    private readonly ILogger _logger;
    private readonly CancellationToken _cancellationToken;
    private readonly Lock _gate = new();
    private LectioStage _stage = LectioStage.Reading;
    private double _percent;
    private int _embedded;
    private bool _closed;

    public IngestionProgressReporter(
        IProgress<IngestionProgress> progress,
        string documentId,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        _progress = progress;
        _documentId = documentId;
        _logger = logger;
        _cancellationToken = cancellationToken;
    }

    /// <summary>
    /// Reports the position inside a stage, where <paramref name="fraction"/> runs from 0 to 1.
    /// </summary>
    public void Report(LectioStage stage, double fraction, int? processed = null, int? total = null)
    {
        lock (_gate)
        {
            // The run already succeeded when Completed is reported, so a late cancellation must not hide it.
            if (_closed || stage < _stage || (stage != LectioStage.Completed && _cancellationToken.IsCancellationRequested))
            {
                return;
            }

            (double start, double end) = GetRange(stage);
            double bounded = double.IsFinite(fraction) ? Math.Clamp(fraction, 0d, 1d) : 0d;

            _stage = stage;
            _percent = Math.Max(_percent, start + ((end - start) * bounded));

            try
            {
                _progress.Report(new IngestionProgress
                {
                    DocumentId = _documentId,
                    Stage = stage,
                    Percent = _percent,
                    Processed = processed,
                    Total = total,
                });
            }
            catch (Exception ex)
            {
                _logger.LogWarning(
                    ex,
                    "Progress receiver failed at stage {Stage} for document '{DocumentId}'; ingestion continues.",
                    stage,
                    _documentId);
            }
        }
    }

    /// <summary>
    /// Counts and reports one finished embedding batch. Counting happens under the same lock as reporting
    /// so batches finishing out of order still yield increasing numbers.
    /// </summary>
    public void ReportEmbedded(int count, int total)
    {
        lock (_gate)
        {
            _embedded += count;
            Report(LectioStage.Embedding, (double)_embedded / total, _embedded, total);
        }
    }

    /// <summary>
    /// Drops any notification arriving after the run ended.
    /// </summary>
    public void Close()
    {
        lock (_gate)
        {
            _closed = true;
        }
    }

    void IProgress<PipelineProgress>.Report(PipelineProgress value)
    {
        if (value is { Stage: LectioStage.Parsing or LectioStage.Chunking })
        {
            Report(value.Stage, value.Percent / 100d, value.Processed, value.Total);
        }
    }

    private static (double Start, double End) GetRange(LectioStage stage) => stage switch
    {
        LectioStage.Reading => (0d, 5d),
        LectioStage.Parsing => (5d, 30d),
        LectioStage.Chunking => (30d, 35d),
        LectioStage.Embedding => (35d, 85d),
        LectioStage.Indexing => (85d, 99d),
        LectioStage.Completed => (100d, 100d),
        _ => throw new ArgumentOutOfRangeException(nameof(stage), stage, "Stage is not an ingestion progress stage."),
    };
}
