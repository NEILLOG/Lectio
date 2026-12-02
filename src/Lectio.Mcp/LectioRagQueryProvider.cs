using Lectio.Rag.Abstractions;

namespace Lectio.Mcp;

/// <summary>
/// Default <see cref="IRagQueryProvider"/> bridge that delegates MCP knowledge base queries
/// to <see cref="IRetrievalPipeline"/> and <see cref="IDocumentStore"/>.
/// </summary>
public sealed class LectioRagQueryProvider : IRagQueryProvider
{
    private readonly IRetrievalPipeline _retrievalPipeline;
    private readonly IDocumentStore _documentStore;

    /// <summary>
    /// Initializes a new instance of the <see cref="LectioRagQueryProvider"/> class.
    /// </summary>
    /// <param name="retrievalPipeline">The RAG retrieval pipeline used for semantic vector search and reranking.</param>
    /// <param name="documentStore">The metadata and full-section document store.</param>
    public LectioRagQueryProvider(
        IRetrievalPipeline retrievalPipeline,
        IDocumentStore documentStore)
    {
        ArgumentNullException.ThrowIfNull(retrievalPipeline);
        ArgumentNullException.ThrowIfNull(documentStore);

        _retrievalPipeline = retrievalPipeline;
        _documentStore = documentStore;
    }

    /// <inheritdoc />
    public async Task<RagSearchResult> SearchAsync(
        RagSearchRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Query);
        ArgumentOutOfRangeException.ThrowIfLessThan(request.TopK, 1);

        var retrievalRequest = new RetrievalRequest
        {
            Query = request.Query,
            KnowledgeBaseId = request.KnowledgeBaseId,
            TopK = request.TopK,
            MinScore = request.MinScore,
            Filters = request.Filters,
        };

        RetrievalResult retrievalResult = await _retrievalPipeline
            .RetrieveAsync(retrievalRequest, cancellationToken)
            .ConfigureAwait(false);

        RagSearchHit[] hits = retrievalResult.Hits
            .Select(static hit => new RagSearchHit
            {
                DocumentId = hit.DocumentId,
                FileName = hit.FileName,
                Score = hit.FinalScore,
                Content = hit.Content,
                ContextHeader = hit.ContextHeader,
                Source = hit.Source,
            })
            .ToArray();

        return new RagSearchResult
        {
            Query = retrievalResult.Query,
            TotalCount = hits.Length,
            Hits = hits,
        };
    }

    /// <inheritdoc />
    public async Task<DocumentSectionDetail?> GetDocumentSectionAsync(
        string documentId,
        string pageOrSheet,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(documentId);
        ArgumentException.ThrowIfNullOrWhiteSpace(pageOrSheet);

        StoredSectionRecord? section = await _documentStore
            .GetSectionAsync(documentId, pageOrSheet, cancellationToken)
            .ConfigureAwait(false);

        if (section is null)
        {
            return null;
        }

        StoredDocumentRecord? document = await _documentStore
            .GetDocumentAsync(section.DocumentId, cancellationToken)
            .ConfigureAwait(false);

        return new DocumentSectionDetail
        {
            DocumentId = section.DocumentId,
            FileName = document?.FileName ?? section.DocumentId,
            PageOrSheet = section.PageOrSheetKey,
            Title = section.Title,
            Content = section.Content,
            HeadingPath = section.HeadingPath,
            Metadata = section.Metadata,
        };
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<KnowledgeBaseInfo>> ListKnowledgeBasesAsync(
        CancellationToken cancellationToken = default)
    {
        IReadOnlyList<StoredKnowledgeBaseSummary> summaries = await _documentStore
            .ListKnowledgeBasesAsync(cancellationToken)
            .ConfigureAwait(false);

        return summaries
            .Select(static summary => new KnowledgeBaseInfo
            {
                Id = summary.Id,
                Name = summary.Name,
                Description = summary.Description,
                DocumentCount = summary.DocumentCount,
                UpdatedAt = summary.UpdatedAt,
            })
            .ToArray();
    }
}
