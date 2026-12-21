using System.Diagnostics;

using Lectio.Abstractions;
using Lectio.Rag.Abstractions;

using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.VectorData;

namespace Lectio.Rag;

/// <summary>
/// Default <see cref="IRetrievalPipeline"/> implementation orchestrating query embedding generation,
/// vector similarity recall with metadata filtering, and optional semantic reranking via <see cref="IReranker"/>.
/// </summary>
public sealed class LectioRetrievalPipeline : IRetrievalPipeline
{
    private readonly IEmbeddingGenerator<string, Embedding<float>> _embeddingGenerator;
    private readonly VectorStore _vectorStore;
    private readonly IReranker? _reranker;
    private readonly LectioVectorStoreOptions _vectorStoreOptions;
    private readonly ILogger<LectioRetrievalPipeline> _logger;

    /// <summary>
    /// Initializes a new instance of <see cref="LectioRetrievalPipeline"/> using <see cref="IOptions{TOptions}"/>.
    /// </summary>
    /// <param name="embeddingGenerator">Embedding generator converting search queries into float vectors.</param>
    /// <param name="vectorStore">Vector store containing indexed <see cref="LectioVectorRecord"/> chunks.</param>
    /// <param name="reranker">Optional semantic reranker; when <see langword="null"/>, vector similarity ranking is returned directly.</param>
    /// <param name="vectorStoreOptions">Optional vector store configuration.</param>
    /// <param name="logger">Optional logger instance.</param>
    public LectioRetrievalPipeline(
        IEmbeddingGenerator<string, Embedding<float>> embeddingGenerator,
        VectorStore vectorStore,
        IReranker? reranker = null,
        IOptions<LectioVectorStoreOptions>? vectorStoreOptions = null,
        ILogger<LectioRetrievalPipeline>? logger = null)
        : this(
            embeddingGenerator,
            vectorStore,
            reranker,
            vectorStoreOptions?.Value ?? new LectioVectorStoreOptions(),
            logger)
    {
    }

    /// <summary>
    /// Initializes a new instance of <see cref="LectioRetrievalPipeline"/> using direct <see cref="LectioVectorStoreOptions"/>.
    /// </summary>
    /// <param name="embeddingGenerator">Embedding generator converting search queries into float vectors.</param>
    /// <param name="vectorStore">Vector store containing indexed <see cref="LectioVectorRecord"/> chunks.</param>
    /// <param name="reranker">Optional semantic reranker; when <see langword="null"/>, vector similarity ranking is returned directly.</param>
    /// <param name="vectorStoreOptions">Vector store configuration.</param>
    /// <param name="logger">Optional logger instance.</param>
    public LectioRetrievalPipeline(
        IEmbeddingGenerator<string, Embedding<float>> embeddingGenerator,
        VectorStore vectorStore,
        IReranker? reranker,
        LectioVectorStoreOptions vectorStoreOptions,
        ILogger<LectioRetrievalPipeline>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(embeddingGenerator);
        ArgumentNullException.ThrowIfNull(vectorStore);
        ArgumentNullException.ThrowIfNull(vectorStoreOptions);
        vectorStoreOptions.Validate();

        _embeddingGenerator = embeddingGenerator;
        _vectorStore = vectorStore;
        _reranker = reranker;
        _vectorStoreOptions = vectorStoreOptions;
        _logger = logger ?? NullLogger<LectioRetrievalPipeline>.Instance;
    }

    /// <inheritdoc />
    public async Task<RetrievalResult> RetrieveAsync(
        RetrievalRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Query);
        ArgumentOutOfRangeException.ThrowIfLessThan(request.TopK, 1);

        if (request.RecallTopK is < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                request.RecallTopK,
                "RecallTopK must be at least 1 when specified.");
        }

        Stopwatch stopwatch = Stopwatch.StartNew();

        RetrievalFilter filter = RetrievalFilter.Create(request);
        if (filter.MatchesNothing)
        {
            return CreateEmptyResult(request, stopwatch);
        }

        Embedding<float> queryEmbedding = await RagOperation.RunAsync(
            RagDependency.Embedding,
            LectioStage.Embedding,
            () => _embeddingGenerator.GenerateAsync(
                request.Query,
                EmbeddingRequestOptions.Create(request.EmbeddingProperties),
                cancellationToken),
            cancellationToken).ConfigureAwait(false);

        bool shouldRerank = request.EnableRerank && _reranker is not null;
        int effectiveRecallTopK = request.RecallTopK ?? (shouldRerank ? Math.Max(request.TopK * 3, 20) : request.TopK);

        List<VectorSearchResult<LectioVectorRecord>> recalled = await RagOperation.RunAsync(
            RagDependency.VectorStore,
            LectioStage.Searching,
            () => RecallAsync(request, queryEmbedding.Vector, filter, effectiveRecallTopK, cancellationToken),
            cancellationToken).ConfigureAwait(false);

        int totalCandidates = recalled.Count;
        if (totalCandidates == 0)
        {
            return CreateEmptyResult(request, stopwatch);
        }

        IReadOnlyList<RetrievalHit> hits;
        bool reranked = false;

        if (shouldRerank)
        {
            hits = await RerankCandidatesAsync(request, recalled, cancellationToken).ConfigureAwait(false);
            reranked = true;
        }
        else
        {
            hits = BuildVectorOnlyHits(recalled, request);
        }

        stopwatch.Stop();
        _logger.LogDebug(
            "Retrieved {HitCount} hit(s) from {CandidateCount} candidate(s) (Reranked={Reranked}) in {ElapsedMs}ms.",
            hits.Count,
            totalCandidates,
            reranked,
            stopwatch.ElapsedMilliseconds);

        return new RetrievalResult
        {
            Query = request.Query,
            Hits = hits,
            TotalCandidates = totalCandidates,
            Reranked = reranked,
            Duration = stopwatch.Elapsed,
        };
    }

    private static RetrievalResult CreateEmptyResult(RetrievalRequest request, Stopwatch stopwatch)
    {
        stopwatch.Stop();
        return new RetrievalResult
        {
            Query = request.Query,
            Hits = [],
            TotalCandidates = 0,
            Reranked = false,
            Duration = stopwatch.Elapsed,
        };
    }

    private async Task<List<VectorSearchResult<LectioVectorRecord>>> RecallAsync(
        RetrievalRequest request,
        ReadOnlyMemory<float> queryVector,
        RetrievalFilter filter,
        int recallTopK,
        CancellationToken cancellationToken)
    {
        string collectionName = string.IsNullOrWhiteSpace(request.CollectionName)
            ? _vectorStoreOptions.CollectionName
            : request.CollectionName.Trim();

        VectorStoreCollectionDefinition definition = LectioVectorRecord.CreateCollectionDefinition(
            ResolveDimensions(queryVector),
            _vectorStoreOptions.DistanceFunction,
            _vectorStoreOptions.IndexKind);

        VectorStoreCollection<string, LectioVectorRecord> collection =
            _vectorStore.GetCollection<string, LectioVectorRecord>(collectionName, definition);

        List<VectorSearchResult<LectioVectorRecord>> recalled = [];
        if (!await collection.CollectionExistsAsync(cancellationToken).ConfigureAwait(false))
        {
            return recalled;
        }

        int fetchTopK = filter.HasMetadataConditions ? Math.Max(recallTopK * 4, 50) : recallTopK;
        VectorSearchOptions<LectioVectorRecord> searchOptions = new()
        {
            Filter = filter.VectorFilter,
            IncludeVectors = false,
        };

        await foreach (VectorSearchResult<LectioVectorRecord> result in collection
                           .SearchAsync(queryVector, fetchTopK, searchOptions, cancellationToken)
                           .ConfigureAwait(false))
        {
            if (!filter.MatchesMetadata(result.Record))
            {
                continue;
            }

            recalled.Add(result);
            if (recalled.Count >= recallTopK)
            {
                break;
            }
        }

        return recalled;
    }

    private int ResolveDimensions(ReadOnlyMemory<float> queryVector)
    {
        if (_vectorStoreOptions.VectorDimensions is { } configured && configured > 0)
        {
            return configured;
        }

        if (queryVector.Length > 0)
        {
            return queryVector.Length;
        }

        int? metadataDimensions = _embeddingGenerator
            .GetService<EmbeddingGeneratorMetadata>()?
            .DefaultModelDimensions;

        if (metadataDimensions is > 0)
        {
            return metadataDimensions.Value;
        }

        return _vectorStoreOptions.DefaultDynamicDimensions;
    }

    private async Task<IReadOnlyList<RetrievalHit>> RerankCandidatesAsync(
        RetrievalRequest request,
        List<VectorSearchResult<LectioVectorRecord>> recalled,
        CancellationToken cancellationToken)
    {
        List<RerankCandidate> candidates = new(recalled.Count);
        for (int i = 0; i < recalled.Count; i++)
        {
            LectioVectorRecord record = recalled[i].Record;
            candidates.Add(new RerankCandidate
            {
                Id = record.Id,
                Text = record.Content,
                InitialScore = recalled[i].Score ?? 0d,
                Metadata = record.GetMetadata(),
            });
        }

        RerankOptions rerankOptions = new()
        {
            TopN = request.TopK,
            MinScore = request.MinScore,
        };

        IReadOnlyList<RerankResult> rerankResults = await _reranker!
            .RerankAsync(request.Query, candidates, rerankOptions, cancellationToken)
            .ConfigureAwait(false);

        List<RetrievalHit> hits = new(Math.Min(rerankResults.Count, request.TopK));
        foreach (RerankResult rerankResult in rerankResults)
        {
            if (request.MinScore.HasValue && rerankResult.Score < request.MinScore.Value)
            {
                continue;
            }

            VectorSearchResult<LectioVectorRecord>? matched = null;
            if (rerankResult.OriginalIndex >= 0 && rerankResult.OriginalIndex < recalled.Count &&
                string.Equals(recalled[rerankResult.OriginalIndex].Record.Id, rerankResult.Id, StringComparison.Ordinal))
            {
                matched = recalled[rerankResult.OriginalIndex];
            }
            else
            {
                matched = recalled.FirstOrDefault(r => string.Equals(r.Record.Id, rerankResult.Id, StringComparison.Ordinal));
            }

            if (matched is null)
            {
                continue;
            }

            LectioVectorRecord record = matched.Record;
            IReadOnlyDictionary<string, string> customMetadata = record.GetMetadata();

            hits.Add(new RetrievalHit
            {
                ChunkId = record.Id,
                DocumentId = record.DocumentId,
                KnowledgeBaseId = record.KnowledgeBaseId,
                FileName = record.FileName,
                Content = record.Content,
                ContextHeader = record.ContextHeader,
                VectorScore = matched.Score ?? 0d,
                RerankScore = rerankResult.Score,
                FinalScore = rerankResult.Score,
                Source = record.ToChunkSourceMetadata(),
                Metadata = customMetadata.Count > 0 ? customMetadata : null,
            });
        }

        return hits
            .OrderByDescending(static h => h.FinalScore)
            .Take(request.TopK)
            .ToArray();
    }

    private static IReadOnlyList<RetrievalHit> BuildVectorOnlyHits(
        List<VectorSearchResult<LectioVectorRecord>> recalled,
        RetrievalRequest request)
    {
        List<RetrievalHit> hits = new(Math.Min(recalled.Count, request.TopK));
        foreach (VectorSearchResult<LectioVectorRecord> result in recalled)
        {
            double vectorScore = result.Score ?? 0d;
            if (request.MinScore.HasValue && vectorScore < request.MinScore.Value)
            {
                continue;
            }

            LectioVectorRecord record = result.Record;
            IReadOnlyDictionary<string, string> customMetadata = record.GetMetadata();

            hits.Add(new RetrievalHit
            {
                ChunkId = record.Id,
                DocumentId = record.DocumentId,
                KnowledgeBaseId = record.KnowledgeBaseId,
                FileName = record.FileName,
                Content = record.Content,
                ContextHeader = record.ContextHeader,
                VectorScore = vectorScore,
                RerankScore = null,
                FinalScore = vectorScore,
                Source = record.ToChunkSourceMetadata(),
                Metadata = customMetadata.Count > 0 ? customMetadata : null,
            });
        }

        return hits
            .OrderByDescending(static h => h.FinalScore)
            .Take(request.TopK)
            .ToArray();
    }
}
