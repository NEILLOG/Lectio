using System.ComponentModel;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace Lectio.Mcp;

/// <summary>
/// Standard MCP tool endpoints delegating RAG knowledge base queries to <see cref="IRagQueryProvider"/>.
/// </summary>
[McpServerToolType]
public sealed class LectioMcpTools
{
    /// <summary>
    /// Minimum allowed <c>topK</c> value for knowledge base searches.
    /// </summary>
    public const int MinTopK = 1;

    /// <summary>
    /// Maximum allowed <c>topK</c> value for knowledge base searches.
    /// </summary>
    public const int MaxTopK = 50;

    internal static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly IRagQueryProvider _queryProvider;

    /// <summary>
    /// Initializes a new instance of the <see cref="LectioMcpTools"/> class.
    /// </summary>
    /// <param name="queryProvider">The pluggable RAG query provider implementation.</param>
    public LectioMcpTools(IRagQueryProvider queryProvider)
    {
        ArgumentNullException.ThrowIfNull(queryProvider);
        _queryProvider = queryProvider;
    }

    /// <summary>
    /// Searches indexed knowledge bases for chunks relevant to a query.
    /// </summary>
    /// <param name="query">Natural language search query or keywords.</param>
    /// <param name="knowledgeBaseId">Optional knowledge base ID to scope the search.</param>
    /// <param name="topK">Maximum number of results to return (clamped to 1..50; defaults to 5).</param>
    /// <param name="minScore">Optional minimum similarity score threshold.</param>
    /// <param name="filters">Optional key-value metadata filters.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>JSON string containing the <see cref="RagSearchResult"/>.</returns>
    /// <exception cref="McpException">Thrown when <paramref name="query"/> is empty or whitespace.</exception>
    [McpServerTool(Name = "search_knowledge_base", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Search indexed RAG knowledge bases for relevant document chunks with source provenance.")]
    public async Task<string> SearchKnowledgeBaseAsync(
        [Description("Natural language query or keywords to search for.")] string query,
        [Description("Optional knowledge base ID to limit the search scope.")] string? knowledgeBaseId = null,
        [Description("Maximum number of hits to return (clamped between 1 and 50, default 5).")] int topK = 5,
        [Description("Optional minimum relevance score threshold.")] double? minScore = null,
        [Description("Optional metadata key-value filters.")] IReadOnlyDictionary<string, string>? filters = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            throw new McpException("Query parameter must not be empty or whitespace.");
        }

        var clampedTopK = Math.Clamp(topK, MinTopK, MaxTopK);
        var request = new RagSearchRequest
        {
            Query = query.Trim(),
            KnowledgeBaseId = string.IsNullOrWhiteSpace(knowledgeBaseId) ? null : knowledgeBaseId.Trim(),
            TopK = clampedTopK,
            MinScore = minScore,
            Filters = filters
        };

        var result = await _queryProvider.SearchAsync(request, cancellationToken).ConfigureAwait(false);
        return JsonSerializer.Serialize(result, JsonOptions);
    }

    /// <summary>
    /// Retrieves full detail for a specific document page or worksheet.
    /// </summary>
    /// <param name="documentId">Unique identifier of the target document.</param>
    /// <param name="pageOrSheet">One-based page number or worksheet name.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>JSON string containing <see cref="DocumentDetailLookupResult"/>.</returns>
    /// <exception cref="McpException">Thrown when <paramref name="documentId"/> or <paramref name="pageOrSheet"/> is empty or whitespace.</exception>
    [McpServerTool(Name = "get_document_detail", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Retrieve full section content and metadata for a specific document page or worksheet.")]
    public async Task<string> GetDocumentDetailAsync(
        [Description("Unique identifier of the document.")] string documentId,
        [Description("One-based page number (e.g. '3') or worksheet name (e.g. '營收表').")] string pageOrSheet,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(documentId))
        {
            throw new McpException("DocumentId parameter must not be empty or whitespace.");
        }

        if (string.IsNullOrWhiteSpace(pageOrSheet))
        {
            throw new McpException("PageOrSheet parameter must not be empty or whitespace.");
        }

        var trimmedDocId = documentId.Trim();
        var trimmedPageOrSheet = pageOrSheet.Trim();

        var detail = await _queryProvider
            .GetDocumentSectionAsync(trimmedDocId, trimmedPageOrSheet, cancellationToken)
            .ConfigureAwait(false);

        var response = detail is null
            ? new DocumentDetailLookupResult
            {
                Found = false,
                DocumentId = trimmedDocId,
                PageOrSheet = trimmedPageOrSheet,
                Message = $"找不到文件 '{trimmedDocId}' 的區段 '{trimmedPageOrSheet}'。"
            }
            : new DocumentDetailLookupResult
            {
                Found = true,
                DocumentId = detail.DocumentId,
                PageOrSheet = detail.PageOrSheet,
                Detail = detail
            };

        return JsonSerializer.Serialize(response, JsonOptions);
    }

    /// <summary>
    /// Lists all available knowledge bases exposed by the provider.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>JSON string containing the list of <see cref="KnowledgeBaseInfo"/> records.</returns>
    [McpServerTool(Name = "list_knowledge_bases", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("List all available RAG knowledge bases with document counts and descriptions.")]
    public async Task<string> ListKnowledgeBasesAsync(CancellationToken cancellationToken = default)
    {
        var knowledgeBases = await _queryProvider.ListKnowledgeBasesAsync(cancellationToken).ConfigureAwait(false);
        return JsonSerializer.Serialize(knowledgeBases, JsonOptions);
    }
}
