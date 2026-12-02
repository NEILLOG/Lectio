using System.Text;
using System.Text.Json;
using Lectio.Abstractions;
using Lectio.Mcp;
using Lectio.Rag.Abstractions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Xunit;

namespace Lectio.Integration.Tests;

public sealed class RagEndToEndIntegrationTests
{
    private static string FixturesDir
    {
        get
        {
            string dir = GoldenFixtureGenerator.ResolveFixturesDirectory();
            GoldenFixtureGenerator.EnsureFixturesExist(dir);
            return dir;
        }
    }

    [Fact]
    public async Task FullRagLifecycle_MultiDocumentIngestionDrillDownSearchRerankOverwriteAndDelete_Succeeds()
    {
        await using WebApplication app = CreateValidatedTestApp(services =>
        {
            services
                .AddLectio()
                .UseTextParsers()
                .UseOpenSourceParsers()
                .UseDefaultChunker();

            services
                .AddLectioRag(o => o.CollectionName = "lectio_e2e_chunks")
                .UseInMemoryStores();

            services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(
                new DeterministicLexicalEmbeddingGenerator());

            services.AddLectioMcpWithRag();
            services.AddScoped<LectioMcpTools>();
        });

        await using AsyncServiceScope scope = app.Services.CreateAsyncScope();
        IIngestionPipeline ingestion = scope.ServiceProvider.GetRequiredService<IIngestionPipeline>();
        IRetrievalPipeline retrieval = scope.ServiceProvider.GetRequiredService<IRetrievalPipeline>();
        IDocumentStore documentStore = scope.ServiceProvider.GetRequiredService<IDocumentStore>();
        LectioMcpTools mcpTools = scope.ServiceProvider.GetRequiredService<LectioMcpTools>();

        // 1. Ingest all 5 golden fixtures across two isolated knowledge bases
        IngestionResult excelResult = await IngestFixtureAsync(
            ingestion, "doc-excel", "kb-finance", GoldenFixtureGenerator.ExcelFileName);
        IngestionResult big5Result = await IngestFixtureAsync(
            ingestion, "doc-big5", "kb-finance", GoldenFixtureGenerator.Big5TextFileName);
        IngestionResult wordResult = await IngestFixtureAsync(
            ingestion, "doc-word", "kb-engineering", GoldenFixtureGenerator.WordFileName);
        IngestionResult pptResult = await IngestFixtureAsync(
            ingestion, "doc-ppt", "kb-engineering", GoldenFixtureGenerator.PowerPointFileName);
        IngestionResult pdfResult = await IngestFixtureAsync(
            ingestion, "doc-pdf", "kb-engineering", GoldenFixtureGenerator.MultiPagePdfFileName);

        Assert.True(excelResult.ChunkCount >= 2);
        Assert.Equal(2, excelResult.SectionCount);
        Assert.True(excelResult.EmbeddingTokensUsed > 0);

        Assert.True(big5Result.ChunkCount >= 1);
        Assert.Equal(1, big5Result.SectionCount);

        Assert.True(wordResult.ChunkCount >= 3);
        Assert.True(wordResult.SectionCount >= 3);

        Assert.True(pptResult.ChunkCount >= 2);
        Assert.Equal(2, pptResult.SectionCount);

        Assert.True(pdfResult.ChunkCount >= 2);
        Assert.Equal(3, pdfResult.SectionCount);

        StoredDocumentRecord? storedExcel = await documentStore.GetDocumentAsync("doc-excel");
        StoredDocumentRecord? storedBig5Initial = await documentStore.GetDocumentAsync("doc-big5");
        Assert.NotNull(storedExcel);
        Assert.NotNull(storedBig5Initial);
        Assert.Equal(64, storedExcel.ContentHash?.Length);
        Assert.Equal(64, storedBig5Initial.ContentHash?.Length);

        // 2. Drill-down full section content via IDocumentStore & LectioMcpTools.GetDocumentDetailAsync
        StoredSectionRecord? revenueSheet = await documentStore.GetSectionAsync("doc-excel", "RevenueData");
        Assert.NotNull(revenueSheet);
        Assert.Contains("1358000", revenueSheet.Content, StringComparison.Ordinal);

        string mergedMatrixJson = await mcpTools.GetDocumentDetailAsync("doc-excel", "MergedMatrix");
        using (JsonDocument mergedDoc = JsonDocument.Parse(mergedMatrixJson))
        {
            Assert.True(mergedDoc.RootElement.GetProperty("found").GetBoolean());
            JsonElement detail = mergedDoc.RootElement.GetProperty("detail");
            Assert.Equal("complex_excel.xlsx", detail.GetProperty("fileName").GetString());
            Assert.Contains("colspan=\"2\"", detail.GetProperty("content").GetString(), StringComparison.Ordinal);
        }

        string pptSlide2Json = await mcpTools.GetDocumentDetailAsync("doc-ppt", "2");
        using (JsonDocument pptDoc = JsonDocument.Parse(pptSlide2Json))
        {
            Assert.True(pptDoc.RootElement.GetProperty("found").GetBoolean());
            JsonElement detail = pptDoc.RootElement.GetProperty("detail");
            Assert.Equal("architecture_deck.pptx", detail.GetProperty("fileName").GetString());
            Assert.Contains("Speaker Notes", detail.GetProperty("content").GetString(), StringComparison.Ordinal);
            Assert.Contains("fontconfig", detail.GetProperty("content").GetString(), StringComparison.Ordinal);
        }

        string wordSectionJson = await mcpTools.GetDocumentDetailAsync("doc-word", "2");
        using (JsonDocument wordDoc = JsonDocument.Parse(wordSectionJson))
        {
            Assert.True(wordDoc.RootElement.GetProperty("found").GetBoolean());
            JsonElement detail = wordDoc.RootElement.GetProperty("detail");
            Assert.Equal("structured_word.docx", detail.GetProperty("fileName").GetString());
            Assert.Contains("colspan=\"2\"", detail.GetProperty("content").GetString(), StringComparison.Ordinal);
        }

        // 3. Retrieval with KB isolation + full Source provenance verification (without reranker)
        RetrievalResult financeRetrieval = await retrieval.RetrieveAsync(new RetrievalRequest
        {
            Query = "RevenueUSD 1358000 TOTAL",
            KnowledgeBaseId = "kb-finance",
            TopK = 5,
        });

        Assert.False(financeRetrieval.Reranked);
        Assert.NotEmpty(financeRetrieval.Hits);
        Assert.All(financeRetrieval.Hits, static hit => Assert.Equal("kb-finance", hit.KnowledgeBaseId));
        RetrievalHit topExcelHit = financeRetrieval.Hits[0];
        Assert.Equal("doc-excel", topExcelHit.DocumentId);
        Assert.Equal("complex_excel.xlsx", topExcelHit.FileName);
        Assert.Equal(topExcelHit.VectorScore, topExcelHit.FinalScore);
        Assert.Null(topExcelHit.RerankScore);
        Assert.Equal(DocumentKind.Excel, topExcelHit.Source.DocumentKind);
        Assert.False(string.IsNullOrWhiteSpace(topExcelHit.Source.SheetName));

        string engSearchJson = await mcpTools.SearchKnowledgeBaseAsync(
            query: "StructureAwareChunker PdfPig 切片檢索策略",
            knowledgeBaseId: "kb-engineering",
            topK: 3);

        using (JsonDocument engDoc = JsonDocument.Parse(engSearchJson))
        {
            JsonElement hits = engDoc.RootElement.GetProperty("hits");
            Assert.True(hits.GetArrayLength() >= 1);
            JsonElement topHit = hits[0];
            Assert.Equal("doc-pdf", topHit.GetProperty("documentId").GetString());
            Assert.Equal("sample_multi_page.pdf", topHit.GetProperty("fileName").GetString());
            Assert.Equal("Pdf", topHit.GetProperty("source").GetProperty("documentKind").GetString());
            Assert.True(topHit.GetProperty("source").GetProperty("pageNumber").GetInt32() >= 1);
        }

        // 4. List knowledge bases and verify document counts
        string kbListJson = await mcpTools.ListKnowledgeBasesAsync();
        using (JsonDocument kbDoc = JsonDocument.Parse(kbListJson))
        {
            List<JsonElement> kbs = kbDoc.RootElement.EnumerateArray().ToList();
            Assert.Equal(2, kbs.Count);

            JsonElement engKb = Assert.Single(kbs, e => e.GetProperty("id").GetString() == "kb-engineering");
            JsonElement finKb = Assert.Single(kbs, e => e.GetProperty("id").GetString() == "kb-finance");
            Assert.Equal(3, engKb.GetProperty("documentCount").GetInt32());
            Assert.Equal(2, finKb.GetProperty("documentCount").GetInt32());
        }

        // 5a. Overwrite doc-big5 with new content -> old chunks must be purged, new content searchable
        const string oldUniquePhrase = "不產生任何亂碼或替代字元";
        const string newUniquePhrase = "UPDATED_REVISION_TOKEN_2026";

        RetrievalResult beforeOverwrite = await retrieval.RetrieveAsync(new RetrievalRequest
        {
            Query = "繁體中文企業知識庫 Big5 " + oldUniquePhrase,
            KnowledgeBaseId = "kb-finance",
            TopK = 5,
        });
        Assert.Contains(beforeOverwrite.Hits, static h => h.DocumentId == "doc-big5");

        byte[] updatedBytes = Encoding.UTF8.GetBytes(
            $"Updated enterprise specification document.\n\nMarker: {newUniquePhrase} for verification.");
        await using (var updateStream = new MemoryStream(updatedBytes))
        {
            IngestionResult overwriteResult = await ingestion.IngestAsync(
                updateStream,
                new IngestionRequest
                {
                    DocumentId = "doc-big5",
                    KnowledgeBaseId = "kb-finance",
                    FileName = "sample_big5_updated.txt",
                    OverwriteExisting = true,
                });

            Assert.Equal(1, overwriteResult.ChunkCount);
        }

        StoredDocumentRecord? storedBig5Updated = await documentStore.GetDocumentAsync("doc-big5");
        Assert.NotNull(storedBig5Updated);
        Assert.NotEqual(storedBig5Initial.ContentHash, storedBig5Updated.ContentHash);

        RetrievalResult afterOverwriteOldQuery = await retrieval.RetrieveAsync(new RetrievalRequest
        {
            Query = "繁體中文企業知識庫 Big5 " + oldUniquePhrase,
            KnowledgeBaseId = "kb-finance",
            TopK = 5,
        });
        Assert.DoesNotContain(
            afterOverwriteOldQuery.Hits,
            static h => h.Content.Contains(oldUniquePhrase, StringComparison.Ordinal));

        RetrievalResult afterOverwriteNewQuery = await retrieval.RetrieveAsync(new RetrievalRequest
        {
            Query = newUniquePhrase,
            KnowledgeBaseId = "kb-finance",
            TopK = 5,
        });
        RetrievalHit updatedHit = Assert.Single(afterOverwriteNewQuery.Hits, static h => h.DocumentId == "doc-big5");
        Assert.Contains(newUniquePhrase, updatedHit.Content, StringComparison.Ordinal);

        // 5b. Delete doc-big5 -> vector search returns 0 hits for doc-big5, DB lookup is null, KB count decrements
        await ingestion.DeleteDocumentAsync("doc-big5");

        RetrievalResult afterDeleteSearch = await retrieval.RetrieveAsync(new RetrievalRequest
        {
            Query = newUniquePhrase,
            KnowledgeBaseId = "kb-finance",
            TopK = 5,
        });
        Assert.DoesNotContain(afterDeleteSearch.Hits, static h => h.DocumentId == "doc-big5");

        Assert.Null(await documentStore.GetDocumentAsync("doc-big5"));
        Assert.Null(await documentStore.GetSectionAsync("doc-big5", "1"));

        string deletedDetailJson = await mcpTools.GetDocumentDetailAsync("doc-big5", "1");
        using (JsonDocument deletedDetailDoc = JsonDocument.Parse(deletedDetailJson))
        {
            Assert.False(deletedDetailDoc.RootElement.GetProperty("found").GetBoolean());
        }

        string kbListAfterDeleteJson = await mcpTools.ListKnowledgeBasesAsync();
        using (JsonDocument kbAfterDoc = JsonDocument.Parse(kbListAfterDeleteJson))
        {
            JsonElement finKb = Assert.Single(
                kbAfterDoc.RootElement.EnumerateArray(),
                e => e.GetProperty("id").GetString() == "kb-finance");
            Assert.Equal(1, finKb.GetProperty("documentCount").GetInt32());
        }
    }

    [Fact]
    public async Task RetrievalAndMcpSearch_WithReranker_ReordersCandidatesAndUpdatesFinalScores()
    {
        await using WebApplication app = CreateValidatedTestApp(services =>
        {
            services
                .AddLectio()
                .UseTextParsers()
                .UseOpenSourceParsers()
                .UseDefaultChunker();

            services
                .AddLectioRag()
                .UseInMemoryStores();

            services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(
                new DeterministicLexicalEmbeddingGenerator());
            services.AddSingleton<IReranker, ReverseOrderReranker>();
            services.AddLectioMcpWithRag();
            services.AddScoped<LectioMcpTools>();
        });

        await using AsyncServiceScope scope = app.Services.CreateAsyncScope();
        IIngestionPipeline ingestion = scope.ServiceProvider.GetRequiredService<IIngestionPipeline>();
        IRetrievalPipeline retrieval = scope.ServiceProvider.GetRequiredService<IRetrievalPipeline>();
        LectioMcpTools mcpTools = scope.ServiceProvider.GetRequiredService<LectioMcpTools>();

        await IngestFixtureAsync(ingestion, "doc-word", "kb-engineering", GoldenFixtureGenerator.WordFileName);
        await IngestFixtureAsync(ingestion, "doc-pdf", "kb-engineering", GoldenFixtureGenerator.MultiPagePdfFileName);

        // Baseline without rerank (EnableRerank = false)
        RetrievalResult vectorOnly = await retrieval.RetrieveAsync(new RetrievalRequest
        {
            Query = "StructureAwareChunker PdfPig 切片檢索策略",
            KnowledgeBaseId = "kb-engineering",
            TopK = 4,
            EnableRerank = false,
        });

        Assert.False(vectorOnly.Reranked);
        Assert.True(vectorOnly.Hits.Count >= 2);
        string firstChunkBeforeRerank = vectorOnly.Hits[0].ChunkId;
        string lastChunkBeforeRerank = vectorOnly.Hits[^1].ChunkId;
        Assert.NotEqual(firstChunkBeforeRerank, lastChunkBeforeRerank);

        // With reranker active (default EnableRerank = true)
        RetrievalResult reranked = await retrieval.RetrieveAsync(new RetrievalRequest
        {
            Query = "StructureAwareChunker PdfPig 切片檢索策略",
            KnowledgeBaseId = "kb-engineering",
            TopK = 4,
            RecallTopK = vectorOnly.Hits.Count,
            EnableRerank = true,
        });

        Assert.True(reranked.Reranked);
        Assert.Equal(vectorOnly.Hits.Count, reranked.Hits.Count);
        Assert.Equal(lastChunkBeforeRerank, reranked.Hits[0].ChunkId);
        Assert.Equal(firstChunkBeforeRerank, reranked.Hits[^1].ChunkId);
        Assert.All(reranked.Hits, static hit =>
        {
            Assert.NotNull(hit.RerankScore);
            Assert.Equal(hit.RerankScore!.Value, hit.FinalScore);
        });

        // Verify MCP tool returns reranked score and order
        string mcpJson = await mcpTools.SearchKnowledgeBaseAsync(
            query: "StructureAwareChunker PdfPig 切片檢索策略",
            knowledgeBaseId: "kb-engineering",
            topK: 4);

        using JsonDocument doc = JsonDocument.Parse(mcpJson);
        JsonElement hits = doc.RootElement.GetProperty("hits");
        Assert.True(hits.GetArrayLength() >= 2);
        Assert.Equal(reranked.Hits[0].DocumentId, hits[0].GetProperty("documentId").GetString());
        Assert.Equal(reranked.Hits[0].FinalScore, hits[0].GetProperty("score").GetDouble(), precision: 4);
    }

    [Fact]
    public async Task StreamableHttpMcpEndpoint_WithRealRagPipeline_IngestsAndQueriesGoldenFixtures()
    {
        WebApplicationBuilder builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(RagEndToEndIntegrationTests).Assembly.GetName().Name,
        });

        builder.WebHost.UseTestServer();
        builder.WebHost.UseDefaultServiceProvider(options =>
        {
            options.ValidateScopes = true;
            options.ValidateOnBuild = true;
        });

        builder.Services.AddRouting();
        builder.Services
            .AddLectio()
            .UseTextParsers()
            .UseOpenSourceParsers()
            .UseDefaultChunker();

        builder.Services
            .AddLectioRag()
            .UseInMemoryStores();

        builder.Services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(
            new DeterministicLexicalEmbeddingGenerator());

        builder.Services.AddLectioMcpWithRag(options =>
        {
            options.ServerInfo = new() { Name = "lectio-e2e-mcp", Version = "0.1.0" };
        });

        await using WebApplication app = builder.Build();
        app.MapLectioMcp("/mcp");
        await app.StartAsync();

        try
        {
            await using (AsyncServiceScope scope = app.Services.CreateAsyncScope())
            {
                IIngestionPipeline ingestion = scope.ServiceProvider.GetRequiredService<IIngestionPipeline>();
                await IngestFixtureAsync(ingestion, "doc-excel", "kb-finance", GoldenFixtureGenerator.ExcelFileName);
                await IngestFixtureAsync(ingestion, "doc-ppt", "kb-arch", GoldenFixtureGenerator.PowerPointFileName);
            }

            HttpClient httpClient = app.GetTestClient();
            var transport = new HttpClientTransport(
                new HttpClientTransportOptions
                {
                    Endpoint = new Uri(httpClient.BaseAddress!, "/mcp"),
                    TransportMode = HttpTransportMode.StreamableHttp,
                },
                httpClient,
                ownsHttpClient: false);

            await using McpClient mcpClient = await McpClient.CreateAsync(transport);

            CallToolResult listResult = await mcpClient.CallToolAsync("list_knowledge_bases");
            Assert.NotEqual(true, listResult.IsError);
            string listJson = Assert.Single(listResult.Content.OfType<TextContentBlock>()).Text;
            using (JsonDocument listDoc = JsonDocument.Parse(listJson))
            {
                Assert.Equal(2, listDoc.RootElement.GetArrayLength());
            }

            CallToolResult searchResult = await mcpClient.CallToolAsync(
                "search_knowledge_base",
                new Dictionary<string, object?>
                {
                    ["query"] = "RevenueUSD 1358000",
                    ["knowledgeBaseId"] = "kb-finance",
                    ["topK"] = 3,
                });

            Assert.NotEqual(true, searchResult.IsError);
            string searchJson = Assert.Single(searchResult.Content.OfType<TextContentBlock>()).Text;
            using (JsonDocument searchDoc = JsonDocument.Parse(searchJson))
            {
                JsonElement hit = searchDoc.RootElement.GetProperty("hits")[0];
                Assert.Equal("doc-excel", hit.GetProperty("documentId").GetString());
                Assert.Equal("complex_excel.xlsx", hit.GetProperty("fileName").GetString());
            }

            CallToolResult detailResult = await mcpClient.CallToolAsync(
                "get_document_detail",
                new Dictionary<string, object?>
                {
                    ["documentId"] = "doc-ppt",
                    ["pageOrSheet"] = "1",
                });

            Assert.NotEqual(true, detailResult.IsError);
            string detailJson = Assert.Single(detailResult.Content.OfType<TextContentBlock>()).Text;
            using (JsonDocument detailDoc = JsonDocument.Parse(detailJson))
            {
                Assert.True(detailDoc.RootElement.GetProperty("found").GetBoolean());
                Assert.Contains("企業解析架構", detailDoc.RootElement.GetProperty("detail").GetProperty("content").GetString(), StringComparison.Ordinal);
            }
        }
        finally
        {
            await app.StopAsync();
        }
    }

    private static WebApplication CreateValidatedTestApp(Action<IServiceCollection> configureServices)
    {
        WebApplicationBuilder builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(RagEndToEndIntegrationTests).Assembly.GetName().Name,
        });

        builder.WebHost.UseTestServer();
        builder.WebHost.UseDefaultServiceProvider(options =>
        {
            options.ValidateScopes = true;
            options.ValidateOnBuild = true;
        });

        builder.Services.AddRouting();
        configureServices(builder.Services);

        return builder.Build();
    }

    private static async Task<IngestionResult> IngestFixtureAsync(
        IIngestionPipeline ingestion,
        string documentId,
        string knowledgeBaseId,
        string fileName)
    {
        string path = Path.Combine(FixturesDir, fileName);
        await using FileStream stream = File.OpenRead(path);

        return await ingestion.IngestAsync(
            stream,
            new IngestionRequest
            {
                DocumentId = documentId,
                KnowledgeBaseId = knowledgeBaseId,
                FileName = fileName,
            });
    }

    private sealed class DeterministicLexicalEmbeddingGenerator : IEmbeddingGenerator<string, Embedding<float>>
    {
        private const int Dimensions = 16;

        private static readonly string[][] TopicKeywords =
        [
            ["RevenueData", "RevenueUSD", "TOTAL", "1358000", "MergedMatrix", "DeptCode", "營收"],
            ["系統架構總覽", "Architecture Overview", "表格與資料處理", "視覺與切片整合", "VLM", "P99", "檢索召回率"],
            ["企業解析架構", "部署拓樸與矩陣", "Noto CJK", "講者備忘", "fontconfig", "Deployment"],
            ["繁體中文企業知識庫", "Big5", "950", "亂碼", "替代字元", "不產生任何亂碼或替代字元"],
            ["StructureAwareChunker", "PdfPig", "Aspose.PDF", "切片檢索策略", "Lectio RAG Document Pipeline", "技術架構總覽"],
            ["UPDATED_REVISION_TOKEN_2026", "sample_big5_updated"],
        ];

        private readonly EmbeddingGeneratorMetadata _metadata =
            new("mock-lexical", new Uri("http://localhost"), "deterministic-lexical-v1", Dimensions);

        public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(
            IEnumerable<string> values,
            EmbeddingGenerationOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            IReadOnlyList<string> inputs = values as IReadOnlyList<string> ?? [.. values];
            GeneratedEmbeddings<Embedding<float>> output = new(inputs.Count);

            long totalTokens = 0;
            foreach (string input in inputs)
            {
                output.Add(new Embedding<float>(ComputeVector(input)));
                totalTokens += Math.Max(1, input.Length / 4);
            }

            output.Usage = new UsageDetails
            {
                InputTokenCount = totalTokens,
                TotalTokenCount = totalTokens,
            };

            return Task.FromResult(output);
        }

        public object? GetService(Type serviceType, object? serviceKey = null)
        {
            if (serviceKey is null && serviceType == typeof(EmbeddingGeneratorMetadata))
            {
                return _metadata;
            }

            return serviceType.IsInstanceOfType(this) ? this : null;
        }

        public void Dispose()
        {
        }

        private static float[] ComputeVector(string text)
        {
            float[] vec = new float[Dimensions];
            vec[Dimensions - 1] = 0.05f;

            for (int topicIndex = 0; topicIndex < TopicKeywords.Length; topicIndex++)
            {
                foreach (string keyword in TopicKeywords[topicIndex])
                {
                    if (text.Contains(keyword, StringComparison.OrdinalIgnoreCase))
                    {
                        vec[topicIndex] += 2.0f;
                    }
                }
            }

            for (int i = 0; i < text.Length; i++)
            {
                int bucket = 6 + (text[i] % 9);
                vec[bucket] += 0.01f;
            }

            float norm = MathF.Sqrt(vec.Sum(static v => v * v));
            if (norm > 0f)
            {
                for (int i = 0; i < vec.Length; i++)
                {
                    vec[i] /= norm;
                }
            }

            return vec;
        }
    }

    private sealed class ReverseOrderReranker : IReranker
    {
        public Task<IReadOnlyList<RerankResult>> RerankAsync(
            string query,
            IReadOnlyList<RerankCandidate> candidates,
            RerankOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            List<RerankResult> reranked = new(candidates.Count);
            int n = candidates.Count;

            for (int i = n - 1; i >= 0; i--)
            {
                double newScore = 0.99d - ((n - 1 - i) * 0.05d);
                reranked.Add(new RerankResult
                {
                    Id = candidates[i].Id,
                    OriginalIndex = i,
                    Score = newScore,
                });
            }

            return Task.FromResult<IReadOnlyList<RerankResult>>(reranked);
        }
    }
}
