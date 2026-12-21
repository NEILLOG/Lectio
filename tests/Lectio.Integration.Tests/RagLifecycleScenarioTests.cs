using System.Text;
using Lectio.Abstractions;
using Lectio.Rag.Abstractions;
using Lectio.Rag.EntityFrameworkCore;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Lectio.Integration.Tests;

/// <summary>
/// Runs the same library-level scenarios against the in-memory document store and the SQLite-backed EF store.
/// </summary>
public sealed class RagLifecycleScenarioTests
{
    public static TheoryData<string> Backends => new() { "memory", "sqlite" };

    private static string FixturesDir
    {
        get
        {
            string dir = GoldenFixtureGenerator.ResolveFixturesDirectory();
            GoldenFixtureGenerator.EnsureFixturesExist(dir);
            return dir;
        }
    }

    [Theory]
    [MemberData(nameof(Backends))]
    public async Task Ingest_WithProgress_ReportsOrderedStagesAndFinishesAtHundred(string backend)
    {
        await using ScenarioHost host = ScenarioHost.Create(backend);
        var progress = new SyncProgress();

        await using FileStream stream = File.OpenRead(Path.Combine(FixturesDir, GoldenFixtureGenerator.WordFileName));
        IngestionResult result = await host.Ingestion.IngestAsync(
            stream,
            new IngestionRequest { DocumentId = "doc-word", KnowledgeBaseId = "kb", FileName = GoldenFixtureGenerator.WordFileName },
            progress);

        Assert.True(result.ChunkCount > 0);
        Assert.NotEmpty(progress.Items);
        for (int i = 1; i < progress.Items.Count; i++)
        {
            Assert.True(progress.Items[i].Percent >= progress.Items[i - 1].Percent, $"Percent decreased at {i}.");
            Assert.True(progress.Items[i].Stage >= progress.Items[i - 1].Stage, $"Stage went backwards at {i}.");
        }

        LectioStage[] expected =
            [LectioStage.Reading, LectioStage.Parsing, LectioStage.Chunking, LectioStage.Embedding, LectioStage.Indexing, LectioStage.Completed];
        Assert.Equal(expected, progress.Items.Select(static p => p.Stage).Distinct());
        Assert.All(progress.Items, static p => Assert.Equal("doc-word", p.DocumentId));
        Assert.Equal(1, progress.Items.Count(static p => p.Stage == LectioStage.Completed));
        Assert.Equal(LectioStage.Completed, progress.Items[^1].Stage);
        Assert.Equal(100, progress.Items[^1].Percent);
    }

    [Theory]
    [MemberData(nameof(Backends))]
    public async Task Hit_SectionIndex_FindsTheRightSectionWhenHeadingsRepeat(string backend)
    {
        await using ScenarioHost host = ScenarioHost.Create(backend);
        const string markdown = """
            # 員工手冊

            ## 注意事項

            Leave requests must be filed three days ahead with the team lead.

            ## 報銷

            Expense claims are reviewed every Friday afternoon.

            ## 注意事項

            Turbine maintenance receipts expire after thirty days.
            """;
        await host.IngestTextAsync("handbook", "kb", markdown, "handbook.md");

        IReadOnlyList<StoredSectionSummary> sections = await host.Store.ListSectionsAsync("handbook");
        StoredSectionSummary[] repeated = [.. sections.Where(static s => s.HeadingPath.Count > 0 && s.HeadingPath[^1] == "注意事項")];
        Assert.Equal(2, repeated.Length);
        Assert.Equal(repeated[0].HeadingPath, repeated[1].HeadingPath);

        RetrievalHit hit = (await host.SearchAsync("turbine maintenance receipts", "kb")).Hits[0];
        Assert.Equal("handbook", hit.DocumentId);
        Assert.Equal(repeated[1].SectionIndex, hit.Source.SectionIndex);

        StoredSectionRecord? section = await host.Store.GetSectionByIndexAsync("handbook", hit.Source.SectionIndex!.Value);
        Assert.NotNull(section);
        Assert.Contains("Turbine maintenance receipts", section.Content, StringComparison.Ordinal);
        Assert.DoesNotContain("Leave requests", section.Content, StringComparison.Ordinal);
        Assert.Equal(repeated[1].ContentLength, section.Content.Length);

        RetrievalHit leave = (await host.SearchAsync("leave requests filed ahead", "kb")).Hits[0];
        Assert.Equal(repeated[0].SectionIndex, leave.Source.SectionIndex);
    }

    [Theory]
    [MemberData(nameof(Backends))]
    public async Task DeleteKnowledgeBase_RemovesOnlyThatKnowledgeBaseAndIsRepeatable(string backend)
    {
        await using ScenarioHost host = ScenarioHost.Create(backend);
        await host.IngestTextAsync("a1", "kb-a", "apple banana cherry orchard harvest");
        await host.IngestTextAsync("a2", "kb-a", "apple pie recipe with cinnamon");
        await host.IngestTextAsync("a3", "kb-a", "apple juice pressing machine");
        await host.IngestTextAsync("b1", "kb-b", "apple banana cherry orchard harvest");
        await host.IngestTextAsync("b2", "kb-b", "database index tuning guide");

        Assert.NotEmpty((await host.SearchAsync("apple", "kb-a")).Hits);

        await host.Ingestion.DeleteKnowledgeBaseAsync("kb-a");

        Assert.Empty((await host.SearchAsync("apple", "kb-a")).Hits);
        Assert.Empty(await host.Store.ListDocumentsAsync("kb-a"));
        Assert.Null(await host.Store.GetDocumentAsync("a1"));
        Assert.DoesNotContain(
            (await host.SearchAsync("apple banana cherry", knowledgeBaseId: null, topK: 20)).Hits,
            static h => h.KnowledgeBaseId == "kb-a");

        Assert.Equal(["b1", "b2"], (await host.Store.ListDocumentsAsync("kb-b")).Select(static d => d.DocumentId));
        RetrievalResult kbB = await host.SearchAsync("apple banana cherry", "kb-b");
        Assert.Equal("b1", kbB.Hits[0].DocumentId);
        Assert.NotNull(await host.Store.GetSectionAsync("b1", "1"));

        await host.Ingestion.DeleteKnowledgeBaseAsync("kb-a");
        await host.Ingestion.DeleteKnowledgeBaseAsync("never-existed");
        Assert.Equal(2, (await host.Store.ListDocumentsAsync("kb-b")).Count);
    }

    [Theory]
    [MemberData(nameof(Backends))]
    public async Task AnyOfFilters_MatchBuiltInFieldsAndCustomMetadata(string backend)
    {
        await using ScenarioHost host = ScenarioHost.Create(backend);
        await host.IngestTextAsync("d1", "kb", "shared topic about leave policy", "hr.txt", new() { ["category"] = "hr" });
        await host.IngestTextAsync("d2", "kb", "shared topic about contracts", "legal.txt", new() { ["category"] = "legal" });
        await host.IngestTextAsync("d3", "kb", "shared topic about budgets", "finance.txt", new() { ["category"] = "finance" });

        RetrievalResult byFileName = await host.SearchAsync(
            "shared topic", "kb", anyOf: new Dictionary<string, IReadOnlyList<string>> { ["FileName"] = ["hr.txt", "finance.txt"] });
        Assert.Equal(["d1", "d3"], byFileName.Hits.Select(static h => h.DocumentId).Order(StringComparer.Ordinal));

        RetrievalResult byDocumentId = await host.SearchAsync(
            "shared topic", "kb", anyOf: new Dictionary<string, IReadOnlyList<string>> { ["DocumentId"] = ["d2", "d3", "missing"] });
        Assert.Equal(["d2", "d3"], byDocumentId.Hits.Select(static h => h.DocumentId).Order(StringComparer.Ordinal));

        RetrievalResult byCategory = await host.SearchAsync(
            "shared topic", "kb", anyOf: new Dictionary<string, IReadOnlyList<string>> { ["category"] = ["hr", "legal"] });
        Assert.Equal(["d1", "d2"], byCategory.Hits.Select(static h => h.DocumentId).Order(StringComparer.Ordinal));

        RetrievalResult combined = await host.SearchAsync(
            "shared topic",
            "kb",
            anyOf: new Dictionary<string, IReadOnlyList<string>> { ["category"] = ["hr", "legal"], ["FileName"] = ["legal.txt", "finance.txt"] });
        Assert.Equal("d2", Assert.Single(combined.Hits).DocumentId);

        RetrievalResult empty = await host.SearchAsync(
            "shared topic", "kb", anyOf: new Dictionary<string, IReadOnlyList<string>> { ["category"] = [] });
        Assert.Empty(empty.Hits);
    }

    [Theory]
    [MemberData(nameof(Backends))]
    public async Task UnparseableInput_FailsWithCodeAndLeavesExistingDataIntact(string backend)
    {
        await using ScenarioHost host = ScenarioHost.Create(backend);
        await host.IngestTextAsync("doc", "kb", "original searchable content about turbines", "doc.txt");
        string[] before = [.. await host.Store.GetChunkIdsByDocumentAsync("doc")];
        Assert.NotEmpty(before);

        // The OLE compound file header is how password-protected OOXML packages are stored.
        byte[] encrypted = [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1, .. new byte[512]];
        LectioException locked = await Assert.ThrowsAsync<LectioException>(() => host.IngestBytesAsync("doc", "kb", "secret.docx", encrypted));
        Assert.Equal(LectioErrorCodes.PasswordProtected, locked.Code);
        Assert.Equal(LectioStage.Parsing, locked.Stage);
        Assert.False(locked.IsTransient);

        LectioException unsupported = await Assert.ThrowsAsync<LectioException>(() =>
            host.IngestBytesAsync("doc", "kb", "archive.xyz", [1, 2, 3]));
        Assert.Equal(LectioErrorCodes.UnsupportedFormat, unsupported.Code);

        LectioException damaged = await Assert.ThrowsAsync<LectioException>(() =>
            host.IngestBytesAsync("doc", "kb", "broken.docx", Encoding.UTF8.GetBytes("this is not a zip package")));
        Assert.Equal(LectioErrorCodes.CorruptedFile, damaged.Code);

        LectioException empty = await Assert.ThrowsAsync<LectioException>(() =>
            host.IngestBytesAsync("doc", "kb", "blank.txt", Encoding.UTF8.GetBytes("   \n  ")));
        Assert.Equal(LectioErrorCodes.EmptyContent, empty.Code);

        Assert.Equal(before, await host.Store.GetChunkIdsByDocumentAsync("doc"));
        RetrievalResult stillThere = await host.SearchAsync("turbines", "kb");
        Assert.Equal("doc", stillThere.Hits[0].DocumentId);
    }

    private sealed class SyncProgress : IProgress<IngestionProgress>
    {
        public List<IngestionProgress> Items { get; } = [];

        public void Report(IngestionProgress value) => Items.Add(value);
    }

    private sealed class ScenarioHost : IAsyncDisposable
    {
        private readonly ServiceProvider _provider;
        private readonly SqliteConnection? _connection;
        private readonly AsyncServiceScope _scope;

        private ScenarioHost(ServiceProvider provider, SqliteConnection? connection)
        {
            _provider = provider;
            _connection = connection;
            _scope = provider.CreateAsyncScope();
        }

        public IIngestionPipeline Ingestion => _scope.ServiceProvider.GetRequiredService<IIngestionPipeline>();

        public IRetrievalPipeline Retrieval => _scope.ServiceProvider.GetRequiredService<IRetrievalPipeline>();

        public IDocumentStore Store => _scope.ServiceProvider.GetRequiredService<IDocumentStore>();

        public static ScenarioHost Create(string backend)
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddLectio().UseTextParsers().UseOpenSourceParsers().UseDefaultChunker();
            services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(new HashingEmbeddingGenerator());
            var rag = services.AddLectioRag().UseInMemoryStores();

            SqliteConnection? connection = null;
            if (backend == "sqlite")
            {
                connection = new SqliteConnection("DataSource=:memory:");
                connection.Open();
                services.AddDbContext<ScenarioDbContext>(o => o.UseSqlite(connection));
                rag.UseEfDocumentStore<ScenarioDbContext>();
            }

            ServiceProvider provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
            if (connection is not null)
            {
                using IServiceScope scope = provider.CreateScope();
                scope.ServiceProvider.GetRequiredService<ScenarioDbContext>().Database.EnsureCreated();
            }

            return new ScenarioHost(provider, connection);
        }

        public Task<IngestionResult> IngestTextAsync(
            string documentId,
            string knowledgeBaseId,
            string text,
            string fileName = "note.txt",
            Dictionary<string, string>? metadata = null) =>
            IngestBytesAsync(documentId, knowledgeBaseId, fileName, Encoding.UTF8.GetBytes(text), metadata);

        public async Task<IngestionResult> IngestBytesAsync(
            string documentId,
            string knowledgeBaseId,
            string fileName,
            byte[] bytes,
            Dictionary<string, string>? metadata = null)
        {
            await using var stream = new MemoryStream(bytes);
            return await Ingestion.IngestAsync(
                stream,
                new IngestionRequest
                {
                    DocumentId = documentId,
                    KnowledgeBaseId = knowledgeBaseId,
                    FileName = fileName,
                    Metadata = metadata,
                });
        }

        public Task<RetrievalResult> SearchAsync(
            string query,
            string? knowledgeBaseId,
            int topK = 10,
            IReadOnlyDictionary<string, IReadOnlyList<string>>? anyOf = null) =>
            Retrieval.RetrieveAsync(new RetrievalRequest
            {
                Query = query,
                KnowledgeBaseId = knowledgeBaseId,
                TopK = topK,
                RecallTopK = 50,
                EnableRerank = false,
                AnyOfFilters = anyOf,
            });

        public async ValueTask DisposeAsync()
        {
            await _scope.DisposeAsync();
            await _provider.DisposeAsync();
            if (_connection is not null)
            {
                await _connection.DisposeAsync();
            }
        }
    }

    private sealed class ScenarioDbContext(DbContextOptions<ScenarioDbContext> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.ApplyLectioDocumentStore();
    }

    /// <summary>Bag-of-words vectors hashed into fixed buckets, so texts sharing words score higher.</summary>
    private sealed class HashingEmbeddingGenerator : IEmbeddingGenerator<string, Embedding<float>>
    {
        private const int Dimensions = 64;

        private readonly EmbeddingGeneratorMetadata _metadata =
            new("hashing", new Uri("http://localhost"), "hashing-v1", Dimensions);

        public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(
            IEnumerable<string> values,
            EmbeddingGenerationOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            var output = new GeneratedEmbeddings<Embedding<float>>();
            long tokens = 0;
            foreach (string value in values)
            {
                float[] vector = new float[Dimensions];
                vector[0] = 0.01f;
                foreach (string word in value.Split([' ', '\n', '\r', '\t', '.', ',', '#', '-', '|', ':'], StringSplitOptions.RemoveEmptyEntries))
                {
                    uint hash = 2166136261;
                    foreach (char c in word.ToLowerInvariant())
                    {
                        hash = (hash ^ c) * 16777619;
                    }

                    vector[hash % Dimensions] += 1f;
                    tokens++;
                }

                float norm = MathF.Sqrt(vector.Sum(static v => v * v));
                for (int i = 0; i < vector.Length; i++)
                {
                    vector[i] /= norm;
                }

                output.Add(new Embedding<float>(vector));
            }

            output.Usage = new UsageDetails { InputTokenCount = tokens, TotalTokenCount = tokens };
            return Task.FromResult(output);
        }

        public object? GetService(Type serviceType, object? serviceKey = null) =>
            serviceKey is null && serviceType == typeof(EmbeddingGeneratorMetadata) ? _metadata
            : serviceType.IsInstanceOfType(this) ? this : null;

        public void Dispose()
        {
        }
    }
}
