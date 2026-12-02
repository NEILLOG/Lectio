using System.Collections.Frozen;
using System.Diagnostics;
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
    private readonly ILectioPipeline _lectioPipeline;
    private readonly IEmbeddingGenerator<string, Embedding<float>> _embeddingGenerator;
    private readonly VectorStore _vectorStore;
    private readonly IDocumentStore _documentStore;
    private readonly LectioVectorStoreOptions _vectorStoreOptions;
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
    {
        ArgumentNullException.ThrowIfNull(lectioPipeline);
        ArgumentNullException.ThrowIfNull(embeddingGenerator);
        ArgumentNullException.ThrowIfNull(vectorStore);
        ArgumentNullException.ThrowIfNull(documentStore);
        ArgumentNullException.ThrowIfNull(vectorStoreOptions);
        vectorStoreOptions.Validate();

        _lectioPipeline = lectioPipeline;
        _embeddingGenerator = embeddingGenerator;
        _vectorStore = vectorStore;
        _documentStore = documentStore;
        _vectorStoreOptions = vectorStoreOptions;
        _logger = logger ?? NullLogger<LectioIngestionPipeline>.Instance;
    }

    /// <inheritdoc />
    public async Task<IngestionResult> IngestAsync(
        Stream content,
        IngestionRequest request,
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

        Stopwatch stopwatch = Stopwatch.StartNew();

        MemoryStream? bufferedStream = null;
        try
        {
            (Stream processStream, string contentHash) = await PrepareStreamAndComputeHashAsync(
                content,
                cancellationToken).ConfigureAwait(false);

            if (!ReferenceEquals(processStream, content))
            {
                bufferedStream = (MemoryStream)processStream;
            }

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

            PipelineResult pipelineResult = await _lectioPipeline
                .ProcessAsync(processStream, parseRequest, request.PipelineOptions, cancellationToken)
                .ConfigureAwait(false);

            ParsedDocument parsedDocument = pipelineResult.Document;
            IReadOnlyList<DocumentChunk> chunks = pipelineResult.Chunks;

            List<StoredSectionRecord> sectionRecords = BuildStoredSections(request.DocumentId, parsedDocument.Sections);

            GeneratedEmbeddings<Embedding<float>>? embeddings = null;
            long? embeddingTokensUsed = null;
            if (chunks.Count > 0)
            {
                embeddings = await _embeddingGenerator
                    .GenerateAsync(chunks.Select(static c => c.Content), options: null, cancellationToken)
                    .ConfigureAwait(false);

                if (embeddings.Count != chunks.Count)
                {
                    throw new InvalidOperationException(
                        $"Embedding generator returned {embeddings.Count} vector(s) for {chunks.Count} chunk(s).");
                }

                embeddingTokensUsed = embeddings.Usage?.TotalTokenCount ?? embeddings.Usage?.InputTokenCount;
            }

            string collectionName = ResolveCollectionName(request.CollectionName);
            int dimensions = ResolveDimensions(embeddings);
            VectorStoreCollectionDefinition definition = LectioVectorRecord.CreateCollectionDefinition(
                dimensions,
                _vectorStoreOptions.DistanceFunction,
                _vectorStoreOptions.IndexKind);

            VectorStoreCollection<string, LectioVectorRecord> collection =
                _vectorStore.GetCollection<string, LectioVectorRecord>(collectionName, definition);

            if (request.OverwriteExisting)
            {
                IReadOnlyList<string> oldChunkIds = await _documentStore
                    .GetChunkIdsByDocumentAsync(request.DocumentId, cancellationToken)
                    .ConfigureAwait(false);

                if (oldChunkIds.Count > 0 &&
                    await collection.CollectionExistsAsync(cancellationToken).ConfigureAwait(false))
                {
                    await collection.DeleteAsync(oldChunkIds, cancellationToken).ConfigureAwait(false);
                }
            }

            List<LectioVectorRecord> vectorRecords = new(chunks.Count);
            List<string> newChunkIds = new(chunks.Count);
            for (int i = 0; i < chunks.Count; i++)
            {
                LectioVectorRecord record = LectioVectorRecord.FromChunk(
                    chunks[i],
                    request.DocumentId,
                    request.KnowledgeBaseId,
                    embeddings![i].Vector,
                    request.Metadata);

                vectorRecords.Add(record);
                newChunkIds.Add(record.Id);
            }

            if (vectorRecords.Count > 0)
            {
                await collection.EnsureCollectionExistsAsync(cancellationToken).ConfigureAwait(false);
                await collection.UpsertAsync(vectorRecords, cancellationToken).ConfigureAwait(false);
            }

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

            try
            {
                await _documentStore
                    .UpsertDocumentAsync(documentRecord, sectionRecords, newChunkIds, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception dbEx)
            {
                await CompensateDeleteVectorsAsync(collection, newChunkIds, request.DocumentId, dbEx).ConfigureAwait(false);
                throw;
            }

            stopwatch.Stop();

            return new IngestionResult
            {
                DocumentId = request.DocumentId,
                KnowledgeBaseId = request.KnowledgeBaseId,
                ChunkCount = vectorRecords.Count,
                SectionCount = sectionRecords.Count,
                EmbeddingTokensUsed = embeddingTokensUsed,
                Warnings = parsedDocument.Warnings,
                Duration = stopwatch.Elapsed,
            };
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

        IReadOnlyList<string> chunkIds = await _documentStore
            .GetChunkIdsByDocumentAsync(documentId, cancellationToken)
            .ConfigureAwait(false);

        if (chunkIds.Count > 0)
        {
            string effectiveCollectionName = ResolveCollectionName(collectionName);
            int dimensions = ResolveDimensions(embeddings: null);
            VectorStoreCollectionDefinition definition = LectioVectorRecord.CreateCollectionDefinition(
                dimensions,
                _vectorStoreOptions.DistanceFunction,
                _vectorStoreOptions.IndexKind);

            VectorStoreCollection<string, LectioVectorRecord> collection =
                _vectorStore.GetCollection<string, LectioVectorRecord>(effectiveCollectionName, definition);

            if (await collection.CollectionExistsAsync(cancellationToken).ConfigureAwait(false))
            {
                await collection.DeleteAsync(chunkIds, cancellationToken).ConfigureAwait(false);
            }
        }

        await _documentStore.DeleteDocumentAsync(documentId, cancellationToken).ConfigureAwait(false);
    }

    private string ResolveCollectionName(string? overrideName)
    {
        return string.IsNullOrWhiteSpace(overrideName)
            ? _vectorStoreOptions.CollectionName
            : overrideName.Trim();
    }

    private int ResolveDimensions(GeneratedEmbeddings<Embedding<float>>? embeddings)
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
        if (newChunkIds.Count == 0)
        {
            return;
        }

        try
        {
            await collection.DeleteAsync(newChunkIds, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception compEx)
        {
            _logger.LogError(
                compEx,
                "Failed to compensate-delete {Count} newly inserted vector(s) for document '{DocumentId}' after document store failure ({ErrorMessage}).",
                newChunkIds.Count,
                documentId,
                originalException.Message);
        }
    }
}
