using System.Text.Json;
using Lectio.Abstractions;
using Lectio.Rag.Abstractions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.AspNetCore;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Xunit;

namespace Lectio.Mcp.Tests;

public sealed class LectioMcpEndpointTests
{
    [Fact]
    public async Task MapLectioMcp_RespondsToInitializeToolsListAndToolCall()
    {
        await using var app = await CreateStartedTestAppAsync(
            services => services.AddLectioMcp<MockRagQueryProvider>(
                configureServer: options =>
                {
                    options.ServerInfo = new() { Name = "lectio-test-mcp", Version = "0.1.0" };
                }),
            "/mcp");

        try
        {
            await using var mcpClient = await CreateMcpClientAsync(app, "/mcp");

            Assert.NotNull(mcpClient.ServerInfo);
            Assert.Equal("lectio-test-mcp", mcpClient.ServerInfo.Name);

            var tools = await mcpClient.ListToolsAsync();
            var toolNames = tools.Select(static t => t.Name).ToHashSet(StringComparer.Ordinal);
            Assert.Equal(3, toolNames.Count);
            Assert.Contains("search_knowledge_base", toolNames);
            Assert.Contains("get_document_detail", toolNames);
            Assert.Contains("list_knowledge_bases", toolNames);

            var searchResult = await mcpClient.CallToolAsync(
                "search_knowledge_base",
                new Dictionary<string, object?>
                {
                    ["query"] = "營收成長",
                    ["topK"] = 3,
                    ["filters"] = new Dictionary<string, string> { ["year"] = "2025" }
                });

            Assert.NotEqual(true, searchResult.IsError);
            var searchJson = ExtractSingleTextPayload(searchResult);
            Assert.Contains("2025年度財務報告.xlsx", searchJson, StringComparison.Ordinal);
            Assert.Contains("營收表", searchJson, StringComparison.Ordinal);
            Assert.DoesNotContain("\\u71df", searchJson, StringComparison.OrdinalIgnoreCase);

            using (var searchDoc = JsonDocument.Parse(searchJson))
            {
                Assert.Equal(1, searchDoc.RootElement.GetProperty("totalCount").GetInt32());
                var firstHit = searchDoc.RootElement.GetProperty("hits")[0];
                Assert.Equal("doc-fin-2025", firstHit.GetProperty("documentId").GetString());
                Assert.Equal("營收表", firstHit.GetProperty("source").GetProperty("sheetName").GetString());
            }

            var detailResult = await mcpClient.CallToolAsync(
                "get_document_detail",
                new Dictionary<string, object?>
                {
                    ["documentId"] = "doc-fin-2025",
                    ["pageOrSheet"] = "營收表"
                });

            Assert.NotEqual(true, detailResult.IsError);
            var detailJson = ExtractSingleTextPayload(detailResult);
            using (var detailDoc = JsonDocument.Parse(detailJson))
            {
                Assert.True(detailDoc.RootElement.GetProperty("found").GetBoolean());
                var detail = detailDoc.RootElement.GetProperty("detail");
                Assert.Equal("年度各季營收明細", detail.GetProperty("title").GetString());
                Assert.Equal("財務部", detail.GetProperty("metadata").GetProperty("department").GetString());
            }

            var listResult = await mcpClient.CallToolAsync("list_knowledge_bases");
            Assert.NotEqual(true, listResult.IsError);
            var listJson = ExtractSingleTextPayload(listResult);
            using (var listDoc = JsonDocument.Parse(listJson))
            {
                Assert.Equal(JsonValueKind.Array, listDoc.RootElement.ValueKind);
                Assert.Equal(2, listDoc.RootElement.GetArrayLength());
            }

            var invalidResult = await mcpClient.CallToolAsync(
                "search_knowledge_base",
                new Dictionary<string, object?>
                {
                    ["query"] = "   "
                });

            Assert.True(invalidResult.IsError);
            var invalidText = ExtractSingleTextPayload(invalidResult);
            Assert.Contains("Query parameter must not be empty or whitespace.", invalidText, StringComparison.Ordinal);
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [Fact]
    public async Task AddLectioMcp_NonGeneric_UsesSeparatelyRegisteredProvider()
    {
        await using var app = await CreateStartedTestAppAsync(
            services =>
            {
                services.AddSingleton<IRagQueryProvider, MockRagQueryProvider>();
                services.AddLectioMcp();
            },
            "/custom-mcp");

        try
        {
            await using var mcpClient = await CreateMcpClientAsync(app, "/custom-mcp");

            var callResult = await mcpClient.CallToolAsync("list_knowledge_bases");
            Assert.NotEqual(true, callResult.IsError);

            var payload = ExtractSingleTextPayload(callResult);
            Assert.Contains("企業財務知識庫", payload, StringComparison.Ordinal);
            Assert.Contains("內部作業規範", payload, StringComparison.Ordinal);
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [Fact]
    public async Task MapLectioMcp_StatefulSessionMode_NegotiatesInitializeAndExecutesTools()
    {
        await using var app = await CreateStartedTestAppAsync(
            services => services.AddLectioMcp<MockRagQueryProvider>(
                configureServer: options =>
                {
                    options.ServerInfo = new() { Name = "lectio-stateful-mcp", Version = "0.1.0" };
                },
                configureTransport: options =>
                {
                    options.SessionMode = HttpServerSessionMode.Stateful;
                }),
            "/stateful-mcp");

        try
        {
            await using var mcpClient = await CreateMcpClientAsync(app, "/stateful-mcp");

            Assert.NotNull(mcpClient.ServerInfo);
            Assert.Equal("lectio-stateful-mcp", mcpClient.ServerInfo.Name);

            var tools = await mcpClient.ListToolsAsync();
            Assert.Equal(3, tools.Count);

            var result = await mcpClient.CallToolAsync(
                "search_knowledge_base",
                new Dictionary<string, object?>
                {
                    ["query"] = "營收成長",
                    ["topK"] = 2
                });

            Assert.NotEqual(true, result.IsError);
            var payload = ExtractSingleTextPayload(result);
            Assert.Contains("2025年度財務報告.xlsx", payload, StringComparison.Ordinal);
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [Fact]
    public async Task AddLectioMcpWithRag_MapsStreamableHttpAndExecutesAllToolsWithScopedStore()
    {
        var retrievalPipeline = new LectioRagQueryProviderTests.StubRetrievalPipeline(req => new RetrievalResult
        {
            Query = req.Query,
            TotalCandidates = 1,
            Hits =
            [
                new RetrievalHit
                {
                    ChunkId = "doc-rag-1:0",
                    DocumentId = "doc-rag-1",
                    KnowledgeBaseId = "kb-rag",
                    FileName = "rag_spec.docx",
                    Content = "Lectio RAG bridge routes MCP tool calls to IRetrievalPipeline.",
                    ContextHeader = "[rag_spec.docx > Overview]",
                    VectorScore = 0.89,
                    FinalScore = 0.89,
                    Source = new ChunkSourceMetadata
                    {
                        FileName = "rag_spec.docx",
                        DocumentKind = DocumentKind.Word,
                        PageNumber = 1,
                        HeadingPath = ["Overview"],
                    },
                },
            ],
        });

        var documentStore = new LectioRagQueryProviderTests.StubDocumentStore
        {
            Document = new StoredDocumentRecord
            {
                DocumentId = "doc-rag-1",
                KnowledgeBaseId = "kb-rag",
                FileName = "rag_spec.docx",
                FileExtension = ".docx",
                DocumentKind = DocumentKind.Word,
                ChunkCount = 1,
            },
            Section = new StoredSectionRecord
            {
                DocumentId = "doc-rag-1",
                SectionIndex = 0,
                PageOrSheetKey = "1",
                Title = "Overview",
                PageNumber = 1,
                HeadingPath = ["Overview"],
                Content = "## Overview\n\nFull section content from IDocumentStore.",
            },
            KnowledgeBases =
            [
                new StoredKnowledgeBaseSummary
                {
                    Id = "kb-rag",
                    Name = "RAG Specification KB",
                    DocumentCount = 1,
                },
            ],
        };

        await using var app = await CreateStartedTestAppAsync(
            services =>
            {
                services.AddSingleton<IRetrievalPipeline>(retrievalPipeline);
                // Register IDocumentStore as Scoped to verify ValidateScopes + AddLectioMcpWithRag avoids captive dependency
                services.AddScoped<IDocumentStore>(_ => documentStore);
                services.AddLectioMcpWithRag(options =>
                {
                    options.ServerInfo = new() { Name = "lectio-rag-mcp", Version = "0.1.0" };
                });
            },
            "/rag-mcp");

        try
        {
            await using var mcpClient = await CreateMcpClientAsync(app, "/rag-mcp");

            var searchResult = await mcpClient.CallToolAsync(
                "search_knowledge_base",
                new Dictionary<string, object?>
                {
                    ["query"] = "Lectio RAG bridge",
                    ["knowledgeBaseId"] = "kb-rag",
                    ["topK"] = 5
                });

            Assert.NotEqual(true, searchResult.IsError);
            var searchJson = ExtractSingleTextPayload(searchResult);
            using (var searchDoc = JsonDocument.Parse(searchJson))
            {
                Assert.Equal(1, searchDoc.RootElement.GetProperty("totalCount").GetInt32());
                var hit = searchDoc.RootElement.GetProperty("hits")[0];
                Assert.Equal("doc-rag-1", hit.GetProperty("documentId").GetString());
                Assert.Equal("rag_spec.docx", hit.GetProperty("fileName").GetString());
                Assert.Equal(0.89, hit.GetProperty("score").GetDouble(), precision: 4);
            }

            var detailResult = await mcpClient.CallToolAsync(
                "get_document_detail",
                new Dictionary<string, object?>
                {
                    ["documentId"] = "doc-rag-1",
                    ["pageOrSheet"] = "1"
                });

            Assert.NotEqual(true, detailResult.IsError);
            var detailJson = ExtractSingleTextPayload(detailResult);
            using (var detailDoc = JsonDocument.Parse(detailJson))
            {
                Assert.True(detailDoc.RootElement.GetProperty("found").GetBoolean());
                var detail = detailDoc.RootElement.GetProperty("detail");
                Assert.Equal("rag_spec.docx", detail.GetProperty("fileName").GetString());
                Assert.Contains("Full section content from IDocumentStore.", detail.GetProperty("content").GetString(), StringComparison.Ordinal);
            }

            var listResult = await mcpClient.CallToolAsync("list_knowledge_bases");
            Assert.NotEqual(true, listResult.IsError);
            var listJson = ExtractSingleTextPayload(listResult);
            using (var listDoc = JsonDocument.Parse(listJson))
            {
                var kb = Assert.Single(listDoc.RootElement.EnumerateArray());
                Assert.Equal("kb-rag", kb.GetProperty("id").GetString());
                Assert.Equal(1, kb.GetProperty("documentCount").GetInt32());
            }
        }
        finally
        {
            await app.StopAsync();
        }
    }

    private static async Task<WebApplication> CreateStartedTestAppAsync(
        Action<IServiceCollection> configureServices,
        string pattern)
    {
        // Use CreateEmptyBuilder so ASP.NET Core does not attach reloadOnChange PhysicalFileProvider
        // watchers (FSEvents on macOS), which can block indefinitely inside sandboxed ~/Documents paths.
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(LectioMcpEndpointTests).Assembly.GetName().Name
        });

        builder.WebHost.UseTestServer();
        builder.WebHost.UseDefaultServiceProvider(options =>
        {
            options.ValidateScopes = true;
            options.ValidateOnBuild = true;
        });

        builder.Services.AddRouting();
        configureServices(builder.Services);

        var app = builder.Build();
        app.MapLectioMcp(pattern);
        await app.StartAsync();

        return app;
    }

    private static Task<McpClient> CreateMcpClientAsync(WebApplication app, string path)
    {
        var httpClient = app.GetTestClient();
        var transport = new HttpClientTransport(
            new HttpClientTransportOptions
            {
                Endpoint = new Uri(httpClient.BaseAddress!, path),
                TransportMode = HttpTransportMode.StreamableHttp
            },
            httpClient,
            ownsHttpClient: false);

        return McpClient.CreateAsync(transport);
    }

    private static string ExtractSingleTextPayload(CallToolResult result)
    {
        var textBlock = Assert.Single(result.Content.OfType<TextContentBlock>());
        return textBlock.Text;
    }
}
