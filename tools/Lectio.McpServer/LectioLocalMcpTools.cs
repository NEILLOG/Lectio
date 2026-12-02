using System.ComponentModel;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using ModelContextProtocol.Server;

namespace Lectio.McpServer;

/// <summary>
/// MCP tool endpoints exposing local open-source document parsing, structure-aware chunking,
/// and supported format discovery over stdio.
/// </summary>
[McpServerToolType]
public sealed class LectioLocalMcpTools
{
    internal static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly OpenSourceDocumentService _documentService;

    /// <summary>
    /// Initializes a new instance of <see cref="LectioLocalMcpTools"/>.
    /// </summary>
    /// <param name="documentService">The open-source document service.</param>
    public LectioLocalMcpTools(OpenSourceDocumentService documentService)
    {
        ArgumentNullException.ThrowIfNull(documentService);
        _documentService = documentService;
    }

    /// <summary>
    /// Parses a local document file into clean Markdown using zero-commercial-license open-source parsers.
    /// </summary>
    [McpServerTool(Name = "parse_document", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Parse a local document (.docx, .xlsx, .xls, .pptx, .pdf, .txt, .md, .csv, code, or image) into structured Markdown.")]
    public async Task<string> ParseDocumentAsync(
        [Description("Local file path to parse.")] string filePath,
        [Description("Enable VLM vision enrichment for scanned PDF pages or images when configured (default: false).")] bool enableVision = false,
        [Description("Optional maximum character count to prevent overly large responses.")] int? maxChars = null,
        CancellationToken cancellationToken = default)
    {
        ParseDocumentResult result = await _documentService
            .ParseToMarkdownAsync(filePath, enableVision, maxChars, cancellationToken)
            .ConfigureAwait(false);

        return JsonSerializer.Serialize(result, JsonOptions);
    }

    /// <summary>
    /// Parses and splits a local document into structure-aware RAG chunks.
    /// </summary>
    [McpServerTool(Name = "chunk_document", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Parse and split a local document into structure-aware chunks preserving headings, tables, and slide boundaries.")]
    public async Task<string> ChunkDocumentAsync(
        [Description("Local file path to parse and chunk.")] string filePath,
        [Description("Target maximum tokens per chunk (clamped to 64..4096, default: 512).")] int maxTokens = 512,
        [Description("Target overlap tokens between adjacent prose chunks (clamped to 0..512, default: 64).")] int overlapTokens = 64,
        [Description("Re-inject table headers when splitting large tables (default: true).")] bool injectTableHeaders = true,
        [Description("Keep each presentation slide as a single chunk when within limits (default: true).")] bool slideAsSingleChunk = true,
        [Description("Enable VLM vision enrichment for scanned PDF pages or images when configured (default: false).")] bool enableVision = false,
        CancellationToken cancellationToken = default)
    {
        ChunkDocumentResult result = await _documentService
            .ChunkFileAsync(
                filePath,
                maxTokens,
                overlapTokens,
                injectTableHeaders,
                slideAsSingleChunk,
                enableVision,
                cancellationToken)
            .ConfigureAwait(false);

        return JsonSerializer.Serialize(result, JsonOptions);
    }

    /// <summary>
    /// Lists supported file extensions, parser capabilities, vision status, and allowed directories.
    /// </summary>
    [McpServerTool(Name = "list_supported_formats", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("List supported file formats, open-source parser capabilities, vision configuration status, and allowed directories.")]
    public Task<string> ListSupportedFormatsAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        SupportedFormatsResult result = _documentService.GetSupportedFormats();
        return Task.FromResult(JsonSerializer.Serialize(result, JsonOptions));
    }
}
