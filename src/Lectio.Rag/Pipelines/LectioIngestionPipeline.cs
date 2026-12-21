using System.Collections.Frozen;
using System.Diagnostics;
using System.Linq.Expressions;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;

using Lectio.Abstractions;
using Lectio.Rag.Abstractions;

using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.VectorData;

namespace Lectio.Rag;

/// <summary>
/// Default <see cref="IIngestionPipeline"/> implementation orchestrating document parsing, vision enrichment,
/// chunking, embedding generation, vector indexing, and metadata/section persistence with compensating vector cleanup.
/// </summary>
public sealed class LectioIngestionPipeline : IIngestionPipeline
{
    private const int DocumentPageSize = 100;
    private const int SweepPageSize = 500;

    private readonly ILectioPipeline _lectioPipeline;
    private readonly IEmbeddingGenerator<string, Embedding<float>> _embeddingGenerator;
    private readonly VectorStore _vectorStore;
    private readonly IDocumentStore _documentStore;
    private readonly LectioVectorStoreOptions _vectorStoreOptions;
    private readonly LectioIngestionOptions _ingestionOptions;
    private readonly ILogger<LectioIngestionPipeline> _logger;

    /// <summary>
    /// Initializes a new instance of <see cref="LectioIngestionPipeline"/> using <see cref="IOptions{TOptions}"/>.
    /// </summary>
    /// <param name="lectioPipeline">Core Lectio parsing, vision, and chunking pipeline.</param>
    /// <param name="embeddingGenerator">Embedding generator converting chunks into float vectors.</param>
    /// <param name="vectorStore">Target vector store where <see cref="LectioVectorRecord"/> entries are indexed.</param>
    /// <param name="documentStore">Metadata and full-section store.</param>
    /// <param name="vectorStoreOptions">Optional vector store configuration.</param>
    /// <param name="logger">Optional logger instance.</param>
    public LectioIngestionPipeline(
        ILectioPipeline lectioPipeline,
        IEmbeddingGenerator<string, Embedding<float>> embeddingGenerator,
        VectorStore vectorStore,
        IDocumentStore documentStore,
        IOptions<LectioVectorStoreOptions>? vectorStoreOptions = null,
        ILogger<LectioIngestionPipeline>? logger = null)
        : this(
            lectioPipeline,
            embeddingGenerator,
            vectorStore,
            documentStore,
            vectorStoreOptions?.Value ?? new LectioVectorStoreOptions(),
            logger)
    {
    }

    /// <summary>
    /// Initializes a new instance of <see cref="LectioIngestionPipeline"/> using <see cref="IOptions{TOptions}"/>,
    /// including the ingestion options.
    /// </summary>
    /// <param name="lectioPipeline">Core Lectio parsing, vision, and chunking pipeline.</param>
    /// <param name="embeddingGenerator">Embedding generator converting chunks into float vectors.</param>
    /// <param name="vectorStore">Target vector store where <see cref="LectioVectorRecord"/> entries are indexed.</param>
    /// <param name="documentStore">Metadata and full-section store.</param>
    /// <param name="ingestionOptions">Ingestion batching configuration.</param>
    /// <param name="vectorStoreOptions">Optional vector store configuration.</param>
    /// <param name="logger">Optional logger instance.</param>
    public LectioIngestionPipeline(
        ILectioPipeline lectioPipeline,
        IEmbeddingGenerator<string, Embedding<float>> embeddingGenerator,
        VectorStore vectorStore,
        IDocumentStore documentStore,
        IOptions<LectioIngestionOptions> ingestionOptions,
        IOptions<LectioVectorStoreOptions>? vectorStoreOptions = null,
        ILogger<LectioIngestionPipeline>? logger = null)
        : this(
            lectioPipeline,
            embeddingGenerator,
            vectorStore,
            documentStore,
            (ingestionOptions ?? throw new ArgumentNullException(nameof(ingestionOptions))).Value,
            vectorStoreOptions?.Value ?? new LectioVectorStoreOptions(),
            logger)
    {
    }

    /// <summary>
    /// Initializes a new instance of <see cref="LectioIngestionPipeline"/> using direct <see cref="LectioVectorStoreOptions"/>.
    /// </summary>
    /// <param name="lectioPipeline">Core Lectio parsing, vision, and chunking pipeline.</param>
    /// <param name="embeddingGenerator">Embedding generator converting chunks into float vectors.</param>
    /// <param name="vectorStore">Target vector store where <see cref="LectioVectorRecord"/> entries are indexed.</param>
    /// <param name="documentStore">Metadata and full-section store.</param>
    /// <param name="vectorStoreOptions">Vector store configuration.</param>
    /// <param name="logger">Optional logger instance.</param>
    public LectioIngestionPipeline(
        ILectioPipeline lectioPipeline,
        IEmbeddingGenerator<string, Embedding<float>> embeddingGenerator,
        VectorStore vectorStore,
        IDocumentStore documentStore,
        LectioVectorStoreOptions vectorStoreOptions,
        ILogger<LectioIngestionPipeline>? logger = null)
        : this(
            lectioPipeline,
            embeddingGenerator,
            vectorStore,
            documentStore,
            new LectioIngestionOptions(),
            vectorStoreOptions,
            logger)
    {
    }

    /// <summary>
    /// Initializes a new instance of <see cref="LectioIngestionPipeline"/> using direct
    /// <see cref="LectioIngestionOptions"/> and <see cref="LectioVectorStoreOptions"/>.
    /// </summary>
    /// <param name="lectioPipeline">Core Lectio parsing, vision, and chunking pipeline.</param>
    /// <param name="embeddingGenerator">Embedding generator converting chunks into float vectors.</param>
    /// <param name="vectorStore">Target vector store where <see cref="LectioVectorRecord"/> entries are indexed.</param>
    /// <param name="documentStore">Metadata and full-section store.</param>
    /// <param name="ingestionOptions">Ingestion batching configuration.</param>
    /// <param name="vectorStoreOptions">Vector store configuration.</param>
    /// <param name="logger">Optional logger instance.</param>
    public LectioIngestionPipeline(
        ILectioPipeline lectioPipeline,
        IEmbeddingGenerator<string, Embedding<float>> embeddingGenerator,
        VectorStore vectorStore,
        IDocumentStore documentStore,
        LectioIngestionOptions ingestionOptions,
        LectioVectorStoreOptions vectorStoreOptions,
        ILogger<LectioIngestionPipeline>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(lectioPipeline);
        ArgumentNullException.ThrowIfNull(embeddingGenerator);
        ArgumentNullException.ThrowIfNull(vectorStore);
        ArgumentNullException.ThrowIfNull(documentStore);
        ArgumentNullException.ThrowIfNull(vectorStoreOptions);
        ArgumentNullException.ThrowIfNull(ingestionOptions);
        vectorStoreOptions.Validate();
        ingestionOptions.Validate();

        _lectioPipeline = lectioPipeline;
        _embeddingGenerator = embeddingGenerator;
        _vectorStore = vectorStore;
        _documentStore = documentStore;
        _vectorStoreOptions = vectorStoreOptions;
        _ingestionOptions = ingestionOptions;
        _logger = logger ?? NullLogger<LectioIngestionPipeline>.Instance;
    }

    /// <inheritdoc />
    public Task<IngestionResult> IngestAsync(
        Stream content,
        IngestionRequest request,
        CancellationToken cancellationToken = default) =>
        IngestAsync(content, request, progress: null, cancellationToken);

    /// <inheritdoc />
    public async Task<IngestionResult> IngestAsync(
        Stream content,
        IngestionRequest request,
        IProgress<IngestionProgress>? progress,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.DocumentId);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.KnowledgeBaseId);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.FileName);

        if (!content.CanRead)
        {
            throw new ArgumentException("Input stream must be readable.", nameof(content));
        }

        IngestionProgressReporter? reporter = progress is null
            ? null
            : new IngestionProgressReporter(progress, request.DocumentId, _logger, cancellationToken);

        try
        {
            return await IngestCoreAsync(content, request, reporter, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            reporter?.Close();
        }
    }

    private async Task<IngestionResult> IngestCoreAsync(
        Stream content,
        IngestionRequest request,
        IngestionProgressReporter? reporter,
        CancellationToken cancellationToken)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();

        MemoryStream? bufferedStream = null;
        try
        {
            reporter?.Report(LectioStage.Reading, 0);
            Stream processStream;
            string contentHash;
            try
            {
                (processStream, contentHash) = await PrepareStreamAndComputeHashAsync(
                    content,
                    cancellationToken).ConfigureAwait(false);
            }
            catch (IOException ex)
            {
                throw new LectioException(
                    LectioErrorCodes.ParseFailed,
                    "Reading the input stream failed.",
                    isTransient: true,
                    LectioStage.Reading,
                    ex);
            }

            if (!ReferenceEquals(processStream, content))
            {
                bufferedStream = (MemoryStream)processStream;
            }

            reporter?.Report(LectioStage.Parsing, 0);
            PipelineResult pipelineResult = await RagOperation.RunAsync(
                RagDependency.Parser,
                LectioStage.Parsing,
                () => ProcessDocumentAsync(processStream, request, reporter, cancellationToken),
                cancellationToken).ConfigureAwait(false);

            ParsedDocument parsedDocument = pipelineResult.Document;
            IReadOnlyList<DocumentChunk> chunks = pipelineResult.Chunks;
            reporter?.Report(LectioStage.Chunking, 1, chunks.Count, chunks.Count);

            if (chunks.Count == 0)
            {
                throw new LectioException(
                    LectioErrorCodes.EmptyContent,
                    "The document produced no chunks to index.",
                    stage: LectioStage.Chunking);
            }

            List<StoredSectionRecord> sectionRecords = BuildStoredSections(request.DocumentId, parsedDocument.Sections);

            reporter?.Report(LectioStage.Embedding, 0, 0, chunks.Count);
            (IReadOnlyList<Embedding<float>> embeddings, long? embeddingTokensUsed) = await RagOperation.RunAsync(
                RagDependency.Embedding,
                LectioStage.Embedding,
                () => GenerateEmbeddingsAsync(chunks, request, reporter, cancellationToken),
                cancellationToken).ConfigureAwait(false);

            List<LectioVectorRecord> vectorRecords = new(chunks.Count);
            List<string> newChunkIds = new(chunks.Count);
            for (int i = 0; i < chunks.Count; i++)
            {
                LectioVectorRecord record = LectioVectorRecord.FromChunk(
                    chunks[i],
                    request.DocumentId,
                    request.KnowledgeBaseId,
                    embeddings[i].Vector,
                    request.Metadata);

                vectorRecords.Add(record);
                newChunkIds.Add(record.Id);
            }

            reporter?.Report(LectioStage.Indexing, 0, 0, chunks.Count);

            IReadOnlyList<string> oldChunkIds = await RagOperation.RunAsync(
                RagDependency.DocumentStore,
                LectioStage.Indexing,
                () => _documentStore.GetChunkIdsByDocumentAsync(request.DocumentId, cancellationToken),
                cancellationToken).ConfigureAwait(false);

            VectorStoreCollection<string, LectioVectorRecord> collection = await RagOperation.RunAsync(
                RagDependency.VectorStore,
                LectioStage.Indexing,
                () => PrepareCollectionAsync(request, oldChunkIds, ResolveDimensions(embeddings), cancellationToken),
                cancellationToken).ConfigureAwait(false);

            DateTimeOffset now = DateTimeOffset.UtcNow;
            StoredDocumentRecord documentRecord = new()
            {
                DocumentId = request.DocumentId,
                KnowledgeBaseId = request.KnowledgeBaseId,
                FileName = parsedDocument.FileName,
                FileExtension = parsedDocument.FileExtension,
                DocumentKind = parsedDocument.DocumentKind,
                ContentHash = contentHash,
                ChunkCount = vectorRecords.Count,
                CreatedAt = now,
                UpdatedAt = now,
                Metadata = request.Metadata is { Count: > 0 }
                    ? request.Metadata.ToFrozenDictionary(StringComparer.Ordinal)
                    : parsedDocument.Metadata,
                Warnings = parsedDocument.Warnings,
            };

            // Without overwrite, vectors of a longer previous version stay in the collection and must remain
            // tracked, otherwise a later delete could not find them by key.
            IReadOnlyList<string> trackedChunkIds = request.OverwriteExisting
                ? newChunkIds
                : [.. newChunkIds.Union(oldChunkIds, StringComparer.Ordinal)];

            try
            {
                await RagOperation.RunAsync(
                    RagDependency.VectorStore,
                    LectioStage.Indexing,
                    () => collection.UpsertAsync(vectorRecords, cancellationToken),
                    cancellationToken).ConfigureAwait(false);

                reporter?.Report(LectioStage.Indexing, 0.7, chunks.Count, chunks.Count);

                await RagOperation.RunAsync(
                    RagDependency.DocumentStore,
                    LectioStage.Indexing,
                    () => _documentStore.UpsertDocumentAsync(documentRecord, sectionRecords, trackedChunkIds, cancellationToken),
                    cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // A failed batch upsert may have written some records, which nothing tracks yet.
                await CompensateDeleteVectorsAsync(collection, newChunkIds, request.DocumentId, ex).ConfigureAwait(false);
                throw;
            }

            reporter?.Report(LectioStage.Indexing, 1, chunks.Count, chunks.Count);
            stopwatch.Stop();

            IngestionResult result = new()
            {
                DocumentId = request.DocumentId,
                KnowledgeBaseId = request.KnowledgeBaseId,
                ChunkCount = vectorRecords.Count,
                SectionCount = sectionRecords.Count,
                EmbeddingTokensUsed = embeddingTokensUsed,
                Warnings = parsedDocument.Warnings,
                Duration = stopwatch.Elapsed,
            };

            reporter?.Report(LectioStage.Completed, 1, chunks.Count, chunks.Count);
            return result;
        }
        finally
        {
            if (bufferedStream is not null)
            {
                await bufferedStream.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    /// <inheritdoc />
    public async Task DeleteDocumentAsync(
        string documentId,
        string? collectionName = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(documentId);

        IReadOnlyList<string> chunkIds = await RagOperation.RunAsync(
            RagDependency.DocumentStore,
            LectioStage.Deleting,
            () => _documentStore.GetChunkIdsByDocumentAsync(documentId, cancellationToken),
            cancellationToken).ConfigureAwait(false);

        await RagOperation.RunAsync(
            RagDependency.VectorStore,
            LectioStage.Deleting,
            async () =>
            {
                VectorStoreCollection<string, LectioVectorRecord> collection =
                    GetCollection(collectionName, ResolveDimensions(embeddings: null));

                if (await collection.CollectionExistsAsync(cancellationToken).ConfigureAwait(false))
                {
                    await DeleteDocumentVectorsAsync(collection, documentId, chunkIds, cancellationToken).ConfigureAwait(false);
                }
            },
            cancellationToken).ConfigureAwait(false);

        await RagOperation.RunAsync(
            RagDependency.DocumentStore,
            LectioStage.Deleting,
            () => _documentStore.DeleteDocumentAsync(documentId, cancellationToken),
            cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Documents are removed one by one, vectors first, so an interrupted run can simply be repeated.
    /// Only the given collection is cleaned. Vectors left behind by interrupted ingestions are found by filtering
    /// on the knowledge base; that step is skipped with a warning when the vector store cannot read by filter.
    /// </remarks>
    public async Task DeleteKnowledgeBaseAsync(
        string knowledgeBaseId,
        string? collectionName = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(knowledgeBaseId);

        VectorStoreCollection<string, LectioVectorRecord>? collection = await RagOperation.RunAsync(
            RagDependency.VectorStore,
            LectioStage.Deleting,
            async () =>
            {
                VectorStoreCollection<string, LectioVectorRecord> candidate =
                    GetCollection(collectionName, ResolveDimensions(embeddings: null));

                return await candidate.CollectionExistsAsync(cancellationToken).ConfigureAwait(false) ? candidate : null;
            },
            cancellationToken).ConfigureAwait(false);

        await DeleteTrackedDocumentsAsync(collection, knowledgeBaseId, cancellationToken).ConfigureAwait(false);

        if (collection is not null)
        {
            SweepOutcome outcome = await RagOperation.RunAsync(
                RagDependency.VectorStore,
                LectioStage.Deleting,
                () => SweepAsync(collection, r => r.KnowledgeBaseId == knowledgeBaseId, cancellationToken),
                cancellationToken).ConfigureAwait(false);

            if (outcome == SweepOutcome.NotSupported)
            {
                _logger.LogWarning(
                    "The vector store cannot read records by filter; skipped the search for untracked vectors of knowledge base '{KnowledgeBaseId}'.",
                    knowledgeBaseId);
            }
            else if (outcome == SweepOutcome.Stalled)
            {
                throw new LectioException(
                    LectioErrorCodes.VectorStoreFailed,
                    "The vector store keeps returning records that were already deleted.",
                    isTransient: true,
                    LectioStage.Deleting);
            }
        }

        await RagOperation.RunAsync(
            RagDependency.DocumentStore,
            LectioStage.Deleting,
            () => _documentStore.DeleteKnowledgeBaseAsync(knowledgeBaseId, cancellationToken),
            cancellationToken).ConfigureAwait(false);
    }

    private async Task DeleteTrackedDocumentsAsync(
        VectorStoreCollection<string, LectioVectorRecord>? collection,
        string knowledgeBaseId,
        CancellationToken cancellationToken)
    {
        HashSet<string> handled = new(StringComparer.Ordinal);
        while (true)
        {
            // Always the first page: handled documents disappear from the listing.
            IReadOnlyList<StoredDocumentRecord> page = await RagOperation.RunAsync(
                RagDependency.DocumentStore,
                LectioStage.Deleting,
                () => _documentStore.ListDocumentsAsync(knowledgeBaseId, skip: 0, take: DocumentPageSize, cancellationToken),
                cancellationToken).ConfigureAwait(false);

            if (page.Count == 0)
            {
                return;
            }

            bool progressed = false;
            foreach (StoredDocumentRecord document in page)
            {
                progressed |= handled.Add(document.DocumentId);

                IReadOnlyList<string> chunkIds = await RagOperation.RunAsync(
                    RagDependency.DocumentStore,
                    LectioStage.Deleting,
                    () => _documentStore.GetChunkIdsByDocumentAsync(document.DocumentId, cancellationToken),
                    cancellationToken).ConfigureAwait(false);

                if (collection is not null && chunkIds.Count > 0)
                {
                    await RagOperation.RunAsync(
                        RagDependency.VectorStore,
                        LectioStage.Deleting,
                        () => collection.DeleteAsync(chunkIds, cancellationToken),
                        cancellationToken).ConfigureAwait(false);
                }

                await RagOperation.RunAsync(
                    RagDependency.DocumentStore,
                    LectioStage.Deleting,
                    () => _documentStore.DeleteDocumentAsync(document.DocumentId, cancellationToken),
                    cancellationToken).ConfigureAwait(false);
            }

            if (!progressed)
            {
                throw new LectioException(
                    LectioErrorCodes.DocumentStoreFailed,
                    "The document store keeps listing documents that were already deleted.",
                    isTransient: true,
                    LectioStage.Deleting);
            }
        }
    }

    private Task<PipelineResult> ProcessDocumentAsync(
        Stream content,
        IngestionRequest request,
        IngestionProgressReporter? reporter,
        CancellationToken cancellationToken)
    {
        ParseRequest parseRequest = new()
        {
            FileName = request.FileName,
            ContentType = request.ContentType,
            EnableVision = request.EnableVision,
            MaxFileSizeBytes = request.MaxFileSizeBytes,
            Password = request.Password,
            CalculateFormulas = request.CalculateFormulas,
            Metadata = request.Metadata,
        };

        return reporter is null
            ? _lectioPipeline.ProcessAsync(content, parseRequest, request.PipelineOptions, cancellationToken)
            : _lectioPipeline.ProcessAsync(content, parseRequest, request.PipelineOptions, reporter, cancellationToken);
    }

    private async Task<(IReadOnlyList<Embedding<float>> Embeddings, long? TokensUsed)> GenerateEmbeddingsAsync(
        IReadOnlyList<DocumentChunk> chunks,
        IngestionRequest request,
        IngestionProgressReporter? reporter,
        CancellationToken cancellationToken)
    {
        if (reporter is null)
        {
            GeneratedEmbeddings<Embedding<float>> all = await GenerateBatchAsync(
                chunks.Select(static c => c.Content),
                chunks.Count,
                request,
                cancellationToken).ConfigureAwait(false);

            return (all, GetTokenCount(all));
        }

        string[][] batches = chunks.Select(static c => c.Content).Chunk(_ingestionOptions.ProgressBatchSize).ToArray();
        GeneratedEmbeddings<Embedding<float>>[] results = new GeneratedEmbeddings<Embedding<float>>[batches.Length];

        using CancellationTokenSource batchCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        int nextBatch = -1;
        Exception? firstFailure = null;

        async Task ProcessBatchesAsync()
        {
            while (!batchCts.IsCancellationRequested)
            {
                int index = Interlocked.Increment(ref nextBatch);
                if (index >= batches.Length)
                {
                    return;
                }

                try
                {
                    results[index] = await GenerateBatchAsync(
                        batches[index],
                        batches[index].Length,
                        request,
                        batchCts.Token).ConfigureAwait(false);

                    reporter.ReportEmbedded(batches[index].Length, chunks.Count);
                }
                catch (Exception ex)
                {
                    // Only the first failure is the cause; later ones are cancellations triggered here.
                    if (Interlocked.CompareExchange(ref firstFailure, ex, null) is null)
                    {
                        await batchCts.CancelAsync().ConfigureAwait(false);
                    }

                    return;
                }
            }
        }

        int workerCount = Math.Min(_ingestionOptions.ProgressConcurrency, batches.Length);
        await Task.WhenAll(Enumerable.Range(0, workerCount).Select(_ => ProcessBatchesAsync())).ConfigureAwait(false);

        cancellationToken.ThrowIfCancellationRequested();
        if (firstFailure is not null)
        {
            ExceptionDispatchInfo.Throw(firstFailure);
        }

        List<Embedding<float>> combined = new(chunks.Count);
        long? tokensUsed = null;
        foreach (GeneratedEmbeddings<Embedding<float>> result in results)
        {
            combined.AddRange(result);
            if (GetTokenCount(result) is { } batchTokens)
            {
                tokensUsed = (tokensUsed ?? 0) + batchTokens;
            }
        }

        return (combined, tokensUsed);
    }

    private async Task<GeneratedEmbeddings<Embedding<float>>> GenerateBatchAsync(
        IEnumerable<string> inputs,
        int expectedCount,
        IngestionRequest request,
        CancellationToken cancellationToken)
    {
        GeneratedEmbeddings<Embedding<float>> embeddings = await _embeddingGenerator
            .GenerateAsync(inputs, EmbeddingRequestOptions.Create(request.EmbeddingProperties), cancellationToken)
            .ConfigureAwait(false);

        if (embeddings.Count != expectedCount)
        {
            throw new InvalidOperationException(
                $"Embedding generator returned {embeddings.Count} vector(s) for {expectedCount} chunk(s).");
        }

        return embeddings;
    }

    private static long? GetTokenCount(GeneratedEmbeddings<Embedding<float>> embeddings) =>
        embeddings.Usage?.TotalTokenCount ?? embeddings.Usage?.InputTokenCount;

    private async Task<VectorStoreCollection<string, LectioVectorRecord>> PrepareCollectionAsync(
        IngestionRequest request,
        IReadOnlyList<string> oldChunkIds,
        int dimensions,
        CancellationToken cancellationToken)
    {
        VectorStoreCollection<string, LectioVectorRecord> collection = GetCollection(request.CollectionName, dimensions);

        // Runs first so an unusable collection (e.g. other dimensions) is detected before old vectors are deleted.
        await collection.EnsureCollectionExistsAsync(cancellationToken).ConfigureAwait(false);

        if (request.OverwriteExisting)
        {
            await DeleteDocumentVectorsAsync(collection, request.DocumentId, oldChunkIds, cancellationToken).ConfigureAwait(false);
        }

        return collection;
    }

    /// <summary>
    /// Deletes the tracked vectors of a document, then any untracked ones an interrupted ingestion left behind.
    /// </summary>
    private async Task DeleteDocumentVectorsAsync(
        VectorStoreCollection<string, LectioVectorRecord> collection,
        string documentId,
        IReadOnlyList<string> trackedChunkIds,
        CancellationToken cancellationToken)
    {
        if (trackedChunkIds.Count > 0)
        {
            await collection.DeleteAsync(trackedChunkIds, cancellationToken).ConfigureAwait(false);
        }

        SweepOutcome outcome = await SweepAsync(collection, r => r.DocumentId == documentId, cancellationToken)
            .ConfigureAwait(false);

        if (outcome != SweepOutcome.Completed)
        {
            // Not a failure: all tracked vectors are gone, and eventually consistent stores may lag behind.
            _logger.LogDebug(
                "Search for untracked vectors of document '{DocumentId}' ended with {Outcome}.",
                documentId,
                outcome);
        }
    }

    private static async Task<SweepOutcome> SweepAsync(
        VectorStoreCollection<string, LectioVectorRecord> collection,
        Expression<Func<LectioVectorRecord, bool>> filter,
        CancellationToken cancellationToken)
    {
        HashSet<string> deleted = new(StringComparer.Ordinal);
        while (true)
        {
            List<string> ids = [];
            try
            {
                await foreach (LectioVectorRecord record in collection
                                   .GetAsync(filter, SweepPageSize, options: null, cancellationToken)
                                   .ConfigureAwait(false))
                {
                    ids.Add(record.Id);
                }
            }
            catch (NotSupportedException)
            {
                return SweepOutcome.NotSupported;
            }

            if (ids.Count == 0)
            {
                return SweepOutcome.Completed;
            }

            int previouslyDeleted = deleted.Count;
            deleted.UnionWith(ids);
            if (deleted.Count == previouslyDeleted)
            {
                return SweepOutcome.Stalled;
            }

            await collection.DeleteAsync(ids, cancellationToken).ConfigureAwait(false);
        }
    }

    private VectorStoreCollection<string, LectioVectorRecord> GetCollection(string? collectionName, int dimensions) =>
        _vectorStore.GetCollection<string, LectioVectorRecord>(
            ResolveCollectionName(collectionName),
            LectioVectorRecord.CreateCollectionDefinition(
                dimensions,
                _vectorStoreOptions.DistanceFunction,
                _vectorStoreOptions.IndexKind));

    private string ResolveCollectionName(string? overrideName)
    {
        return string.IsNullOrWhiteSpace(overrideName)
            ? _vectorStoreOptions.CollectionName
            : overrideName.Trim();
    }

    private int ResolveDimensions(IReadOnlyList<Embedding<float>>? embeddings)
    {
        if (_vectorStoreOptions.VectorDimensions is { } configured && configured > 0)
        {
            return configured;
        }

        int? metadataDimensions = _embeddingGenerator
            .GetService<EmbeddingGeneratorMetadata>()?
            .DefaultModelDimensions;

        if (metadataDimensions is > 0)
        {
            return metadataDimensions.Value;
        }

        if (embeddings is { Count: > 0 } && embeddings[0].Vector.Length > 0)
        {
            return embeddings[0].Vector.Length;
        }

        return _vectorStoreOptions.DefaultDynamicDimensions;
    }

    private static async Task<(Stream Stream, string ContentHash)> PrepareStreamAndComputeHashAsync(
        Stream source,
        CancellationToken cancellationToken)
    {
        if (source.CanSeek)
        {
            long startPosition = source.Position;
            byte[] hashBytes = await SHA256.HashDataAsync(source, cancellationToken).ConfigureAwait(false);
            source.Position = startPosition;
            return (source, Convert.ToHexStringLower(hashBytes));
        }

        MemoryStream buffer = new();
        try
        {
            await source.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
            buffer.Position = 0;
            byte[] hashBytes = await SHA256.HashDataAsync(buffer, cancellationToken).ConfigureAwait(false);
            buffer.Position = 0;
            return (buffer, Convert.ToHexStringLower(hashBytes));
        }
        catch
        {
            await buffer.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static List<StoredSectionRecord> BuildStoredSections(
        string documentId,
        IReadOnlyList<DocumentSection> sections)
    {
        List<StoredSectionRecord> result = new(sections.Count);
        for (int i = 0; i < sections.Count; i++)
        {
            DocumentSection section = sections[i];
            result.Add(new StoredSectionRecord
            {
                DocumentId = documentId,
                SectionIndex = i,
                PageOrSheetKey = InternalSectionMarkdownRenderer.ResolvePageOrSheetKey(section, i),
                Title = section.Title,
                HeadingPath = section.HeadingPath is { Count: > 0 } ? [.. section.HeadingPath] : [],
                PageNumber = section.PageNumber,
                SlideNumber = section.SlideNumber,
                SheetName = section.SheetName,
                Content = InternalSectionMarkdownRenderer.RenderSection(section, i),
            });
        }

        return result;
    }

    private async Task CompensateDeleteVectorsAsync(
        VectorStoreCollection<string, LectioVectorRecord> collection,
        IReadOnlyList<string> newChunkIds,
        string documentId,
        Exception originalException)
    {
        try
        {
            await collection.DeleteAsync(newChunkIds, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception compEx)
        {
            _logger.LogError(
                compEx,
                "Failed to compensate-delete {Count} newly inserted vector(s) for document '{DocumentId}' after indexing failed with {ErrorType}.",
                newChunkIds.Count,
                documentId,
                (originalException.InnerException ?? originalException).GetType().Name);
        }
    }

    private enum SweepOutcome
    {
        Completed,
        NotSupported,
        Stalled,
    }
}
