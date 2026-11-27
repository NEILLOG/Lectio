using System.Text.Json;
using ModelContextProtocol;
using Xunit;

namespace Lectio.Mcp.Tests;

public sealed class LectioMcpToolsTests
{
    [Fact]
    public async Task SearchKnowledgeBaseAsync_ValidQuery_ReturnsUnescapedTraditionalChineseJson()
    {
        var provider = new MockRagQueryProvider();
        var tools = new LectioMcpTools(provider);
        var filters = new Dictionary<string, string> { ["year"] = "2025" };

        var json = await tools.SearchKnowledgeBaseAsync(
            query: "  營收成長分析  ",
            knowledgeBaseId: " kb-finance ",
            topK: 10,
            minScore: 0.75,
            filters: filters);

        Assert.NotNull(provider.LastSearchRequest);
        Assert.Equal("營收成長分析", provider.LastSearchRequest.Query);
        Assert.Equal("kb-finance", provider.LastSearchRequest.KnowledgeBaseId);
        Assert.Equal(10, provider.LastSearchRequest.TopK);
        Assert.Equal(0.75, provider.LastSearchRequest.MinScore);
        Assert.Equal("2025", provider.LastSearchRequest.Filters?["year"]);

        Assert.Contains("2025年度財務報告.xlsx", json, StringComparison.Ordinal);
        Assert.Contains("營收表", json, StringComparison.Ordinal);
        Assert.DoesNotContain("\\u71df", json, StringComparison.OrdinalIgnoreCase);

        using var doc = JsonDocument.Parse(json);
        Assert.Equal(1, doc.RootElement.GetProperty("totalCount").GetInt32());
        var firstHit = doc.RootElement.GetProperty("hits")[0];
        Assert.Equal("doc-fin-2025", firstHit.GetProperty("documentId").GetString());
        Assert.Equal("營收表", firstHit.GetProperty("source").GetProperty("sheetName").GetString());
    }

    [Theory]
    [InlineData(-10, 1)]
    [InlineData(0, 1)]
    [InlineData(1, 1)]
    [InlineData(25, 25)]
    [InlineData(50, 50)]
    [InlineData(999, 50)]
    public async Task SearchKnowledgeBaseAsync_TopK_IsClampedToValidBounds(int requestedTopK, int expectedTopK)
    {
        var provider = new MockRagQueryProvider();
        var tools = new LectioMcpTools(provider);

        _ = await tools.SearchKnowledgeBaseAsync("財報", topK: requestedTopK);

        Assert.NotNull(provider.LastSearchRequest);
        Assert.Equal(expectedTopK, provider.LastSearchRequest.TopK);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task SearchKnowledgeBaseAsync_BlankQuery_ThrowsMcpException(string invalidQuery)
    {
        var tools = new LectioMcpTools(new MockRagQueryProvider());

        await Assert.ThrowsAsync<McpException>(() => tools.SearchKnowledgeBaseAsync(invalidQuery));
    }

    [Fact]
    public async Task GetDocumentDetailAsync_WhenFound_ReturnsStructuredDetail()
    {
        var tools = new LectioMcpTools(new MockRagQueryProvider());

        var json = await tools.GetDocumentDetailAsync("doc-fin-2025", "營收表");

        Assert.Contains("年度各季營收明細", json, StringComparison.Ordinal);
        Assert.Contains("財務部", json, StringComparison.Ordinal);
        Assert.DoesNotContain("\\u8ca1", json, StringComparison.OrdinalIgnoreCase);

        using var doc = JsonDocument.Parse(json);
        Assert.True(doc.RootElement.GetProperty("found").GetBoolean());
        var detail = doc.RootElement.GetProperty("detail");
        Assert.Equal("2025年度財務報告.xlsx", detail.GetProperty("fileName").GetString());
        Assert.Equal("財務部", detail.GetProperty("metadata").GetProperty("department").GetString());
    }

    [Fact]
    public async Task GetDocumentDetailAsync_WhenNotFound_ReturnsStructuredNotFoundResponse()
    {
        var tools = new LectioMcpTools(new MockRagQueryProvider());

        var json = await tools.GetDocumentDetailAsync("doc-missing", "99");

        using var doc = JsonDocument.Parse(json);
        Assert.False(doc.RootElement.GetProperty("found").GetBoolean());
        Assert.Equal("doc-missing", doc.RootElement.GetProperty("documentId").GetString());
        Assert.Equal("99", doc.RootElement.GetProperty("pageOrSheet").GetString());
        var message = doc.RootElement.GetProperty("message").GetString();
        Assert.False(string.IsNullOrWhiteSpace(message));
        Assert.Contains("找不到", message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("", "1")]
    [InlineData("   ", "1")]
    [InlineData("doc-1", "")]
    [InlineData("doc-1", "   ")]
    public async Task GetDocumentDetailAsync_BlankArguments_ThrowsMcpException(string documentId, string pageOrSheet)
    {
        var tools = new LectioMcpTools(new MockRagQueryProvider());

        await Assert.ThrowsAsync<McpException>(() => tools.GetDocumentDetailAsync(documentId, pageOrSheet));
    }

    [Fact]
    public async Task ListKnowledgeBasesAsync_ReturnsAvailableKnowledgeBases()
    {
        var tools = new LectioMcpTools(new MockRagQueryProvider());

        var json = await tools.ListKnowledgeBasesAsync();

        Assert.Contains("企業財務知識庫", json, StringComparison.Ordinal);
        Assert.Contains("內部作業規範", json, StringComparison.Ordinal);
        Assert.DoesNotContain("\\u4f01", json, StringComparison.OrdinalIgnoreCase);

        using var doc = JsonDocument.Parse(json);
        Assert.Equal(JsonValueKind.Array, doc.RootElement.ValueKind);
        Assert.Equal(2, doc.RootElement.GetArrayLength());
        Assert.Equal("kb-finance", doc.RootElement[0].GetProperty("id").GetString());
        Assert.Equal(42, doc.RootElement[0].GetProperty("documentCount").GetInt32());
    }
}
