using System.Data.Common;
using System.Net;
using System.Net.Sockets;

using Lectio.Abstractions;
using Lectio.Rag.Abstractions;

using Microsoft.Extensions.AI;
using Microsoft.Extensions.VectorData;
using Xunit;

namespace Lectio.Rag.Tests;

public sealed class LectioIngestionProgressAndErrorTests
{
    private static readonly LectioStage[] AllStages =
    [
        LectioStage.Reading, LectioStage.Parsing, LectioStage.Chunking,
        LectioStage.Embedding, LectioStage.Indexing, LectioStage.Completed,
    ];

    private readonly HookedVectorStore _vectors = new();
    private readonly HookedDocumentStore _documents = new();
    private int _chunkCount = 10;

    [Fact]
    public async Task Progress_ReportsAllStagesInOrder_OncePerEmbeddingBatch()
    {
        CallbackEmbeddingGenerator embedder = new((_, _, _) => Task.CompletedTask);
        RecordingProgress progress = new();

        IngestionResult result = await IngestAsync(embedder, progress, batchSize: 3);

        Assert.Equal(AllStages, progress.Reports.Select(static r => r.Stage).Distinct());
        AssertMonotonic(progress);
        Assert.All(progress.Reports, static r => Assert.Equal("doc", r.DocumentId));
        Assert.Equal([0, 3, 6, 9, 10], progress.Reports.Where(static r => r.Stage == LectioStage.Embedding).Select(static r => r.Processed!.Value));
        Assert.Equal(100, progress.Reports[^1].Percent);
        Assert.Equal(4, embedder.CallCount);
        Assert.Equal(10, result.EmbeddingTokensUsed);
    }

    [Fact]
    public async Task Progress_ForwardsPipelineProgressIntoStageRanges()
    {
        RecordingProgress progress = new();
        ReportingPipeline pipeline = new(CreateResult,
        [
            new PipelineProgress { Stage = LectioStage.Parsing, Percent = 40, Processed = 2, Total = 5 },
            new PipelineProgress { Stage = LectioStage.Parsing, Percent = 20 },
            new PipelineProgress { Stage = LectioStage.Chunking, Percent = 90 },
            new PipelineProgress { Stage = LectioStage.Parsing, Percent = 95 },
            new PipelineProgress { Stage = LectioStage.Completed, Percent = 100 },
        ]);

        await IngestAsync(new CallbackEmbeddingGenerator((_, _, _) => Task.CompletedTask), progress, pipeline: pipeline);

        AssertMonotonic(progress);
        Assert.Contains(progress.Reports, static r => r is { Stage: LectioStage.Parsing, Percent: 15, Processed: 2, Total: 5 });
        Assert.Contains(progress.Reports, static r => r is { Stage: LectioStage.Chunking, Percent: 34.5 });
        Assert.Equal(AllStages, progress.Reports.Select(static r => r.Stage).Distinct());
    }

    [Fact]
    public async Task Progress_ParallelBatchesFinishingOutOfOrder_KeepOrderAndLimitConcurrency()
    {
        TaskCompletionSource firstRelease = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource bothStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int active = 0;
        int maxActive = 0;
        int started = 0;
        CallbackEmbeddingGenerator embedder = new(async (inputs, _, _) =>
        {
            int now = Interlocked.Increment(ref active);
            lock (bothStarted)
            {
                maxActive = Math.Max(maxActive, now);
            }

            if (Interlocked.Increment(ref started) == 2)
            {
                bothStarted.SetResult();
            }

            await bothStarted.Task;
            if (inputs[0] == "c-0")
            {
                await firstRelease.Task;
            }

            Interlocked.Decrement(ref active);
        });

        // The first batch is released only after all others were reported.
        RecordingProgress progress = new(r =>
        {
            if (r is { Stage: LectioStage.Embedding, Processed: 8 })
            {
                firstRelease.SetResult();
            }
        });

        await IngestAsync(embedder, progress, batchSize: 2, concurrency: 2);

        Assert.Equal(2, maxActive);
        Assert.False(progress.Overlapped);
        AssertMonotonic(progress);
        VectorStoreCollection<string, LectioVectorRecord> collection = _vectors.GetCollection<string, LectioVectorRecord>(
            "chunks",
            LectioVectorRecord.CreateCollectionDefinition(2));
        for (int i = 0; i < 10; i++)
        {
            LectioVectorRecord? record = await collection.GetAsync($"doc:{i}", new RecordRetrievalOptions { IncludeVectors = true });
            Assert.Equal(i, record!.Vector.Span[1]);
        }
    }

    [Fact]
    public async Task WithoutProgress_EmbedsInOneCallWithNullOptions()
    {
        _chunkCount = 100;
        CallbackEmbeddingGenerator embedder = new((_, options, _) =>
        {
            Assert.Null(options);
            return Task.CompletedTask;
        });

        await IngestAsync(embedder, progress: null, batchSize: 3);

        Assert.Equal(1, embedder.CallCount);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EmbeddingProperties_AreForwardedToEveryCall(bool withProgress)
    {
        List<object?> users = [];
        CallbackEmbeddingGenerator embedder = new((_, options, _) =>
        {
            lock (users)
            {
                users.Add(options!.AdditionalProperties!["user"]);
            }

            return Task.CompletedTask;
        });

        await IngestAsync(
            embedder,
            withProgress ? new RecordingProgress() : null,
            batchSize: 5,
            properties: new Dictionary<string, object?> { ["user"] = "u1" });

        Assert.Equal(Enumerable.Repeat<object?>("u1", withProgress ? 2 : 1), users);
    }

    [Fact]
    public async Task ThrowingProgress_DoesNotInterruptIngestion()
    {
        RecordingProgress progress = new(static _ => throw new InvalidOperationException("receiver bug"));

        IngestionResult result = await IngestAsync(new CallbackEmbeddingGenerator((_, _, _) => Task.CompletedTask), progress);

        Assert.Equal(10, result.ChunkCount);
        Assert.Equal(LectioStage.Completed, progress.Reports[^1].Stage);
    }

    [Theory]
    [InlineData(LectioStage.Parsing, LectioErrorCodes.ParseFailed)]
    [InlineData(LectioStage.Chunking, LectioErrorCodes.EmptyContent)]
    [InlineData(LectioStage.Embedding, LectioErrorCodes.EmbeddingFailed)]
    [InlineData(LectioStage.Indexing, LectioErrorCodes.VectorStoreFailed)]
    public async Task Failure_StopsProgressAtFailingStage(LectioStage stage, string expectedCode)
    {
        RecordingProgress progress = new();
        ILectioPipeline? pipeline = stage == LectioStage.Parsing
            ? new FakeLectioPipeline((_, _, _) => throw new InvalidOperationException("boom"))
            : null;
        _chunkCount = stage == LectioStage.Chunking ? 0 : _chunkCount;
        CallbackEmbeddingGenerator embedder = new((_, _, _) =>
            stage == LectioStage.Embedding ? Task.FromException(new InvalidOperationException("boom")) : Task.CompletedTask);
        if (stage == LectioStage.Indexing)
        {
            _vectors.OnCall = static op => ThrowIf(op == "upsert", new VectorStoreException("boom"));
        }

        LectioException ex = await Assert.ThrowsAsync<LectioException>(() => IngestAsync(embedder, progress, pipeline: pipeline));

        Assert.Equal(expectedCode, ex.Code);
        Assert.Equal(stage, ex.Stage);
        Assert.False(ex.IsTransient);
        Assert.Equal(stage, progress.Reports[^1].Stage);
        AssertMonotonic(progress);
    }

    [Theory]
    [InlineData(LectioStage.Reading)]
    [InlineData(LectioStage.Parsing)]
    [InlineData(LectioStage.Embedding)]
    [InlineData(LectioStage.Indexing)]
    public async Task Cancellation_IsNotWrapped_AndStopsProgress(LectioStage stage)
    {
        using CancellationTokenSource cts = new();
        RecordingProgress progress = new(r =>
        {
            if (r.Stage == stage)
            {
                cts.Cancel();
            }
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => IngestAsync(
            new CallbackEmbeddingGenerator((_, _, ct) => Task.FromCanceled(ct.IsCancellationRequested ? ct : new CancellationToken(true))),
            progress,
            embedderOverride: stage == LectioStage.Indexing ? new CallbackEmbeddingGenerator((_, _, _) => Task.CompletedTask) : null,
            cancellationToken: cts.Token));

        Assert.Equal(stage, progress.Reports[^1].Stage);
        Assert.Single(progress.Reports, r => r.Stage == stage);
        Assert.Empty(_documents.Documents);
    }

    [Fact]
    public async Task CancelledCall_ReportedByDriverException_SurfacesAsCancellation()
    {
        using CancellationTokenSource cts = new();
        _documents.OnCall = (op, _) =>
        {
            cts.Cancel();
            throw new FakeDbException(isTransient: false);
        };

        OperationCanceledException ex = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => IngestAsync(
            new CallbackEmbeddingGenerator((_, _, _) => Task.CompletedTask),
            progress: null,
            cancellationToken: cts.Token));

        Assert.IsType<FakeDbException>(ex.InnerException);
    }

    [Fact]
    public async Task FailingBatch_CancelsOthers_AndSurfacesOriginalCause()
    {
        TaskCompletionSource otherStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        bool otherCancelled = false;
        CallbackEmbeddingGenerator embedder = new(async (inputs, _, ct) =>
        {
            if (inputs[0] == "c-0")
            {
                otherStarted.SetResult();
                try
                {
                    await Task.Delay(Timeout.Infinite, ct);
                }
                catch (OperationCanceledException)
                {
                    otherCancelled = true;
                    throw;
                }
            }

            await otherStarted.Task;
            throw new HttpRequestException("busy", null, HttpStatusCode.ServiceUnavailable);
        });

        LectioException ex = await Assert.ThrowsAsync<LectioException>(
            () => IngestAsync(embedder, new RecordingProgress(), batchSize: 1, concurrency: 2));

        Assert.Equal(LectioErrorCodes.EmbeddingUnavailable, ex.Code);
        Assert.IsType<HttpRequestException>(ex.InnerException);
        Assert.True(otherCancelled);
        Assert.Equal(2, embedder.CallCount);
    }

    public static TheoryData<Exception, string, bool> EmbeddingFailures => new()
    {
        { new TimeoutException(), LectioErrorCodes.EmbeddingUnavailable, true },
        { new TaskCanceledException("HttpClient timeout", new TimeoutException()), LectioErrorCodes.EmbeddingUnavailable, true },
        { new HttpRequestException("network"), LectioErrorCodes.EmbeddingUnavailable, true },
        { new HttpRequestException("", null, HttpStatusCode.TooManyRequests), LectioErrorCodes.EmbeddingUnavailable, true },
        { new HttpRequestException("", null, HttpStatusCode.BadGateway), LectioErrorCodes.EmbeddingUnavailable, true },
        { new HttpRequestException("secret text", null, HttpStatusCode.BadRequest), LectioErrorCodes.EmbeddingFailed, false },
        { new InvalidOperationException("secret text"), LectioErrorCodes.EmbeddingFailed, false },
    };

    [Theory]
    [MemberData(nameof(EmbeddingFailures), DisableDiscoveryEnumeration = true)]
    public async Task EmbeddingErrors_AreClassified(Exception failure, string code, bool transient)
    {
        CallbackEmbeddingGenerator embedder = new((_, _, _) => Task.FromException(failure));

        LectioException ex = await Assert.ThrowsAsync<LectioException>(() => IngestAsync(embedder, progress: null));

        Assert.Equal((code, transient, LectioStage.Embedding), (ex.Code, ex.IsTransient, ex.Stage!.Value));
        Assert.Same(failure, ex.InnerException);
        Assert.DoesNotContain("secret", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EmbeddingCountMismatch_IsEmbeddingFailed(bool withProgress)
    {
        FakeEmbeddingGenerator embedder = new(static _ => [[1f, 0f]]);

        LectioException ex = await Assert.ThrowsAsync<LectioException>(
            () => IngestAsync(embedder, withProgress ? new RecordingProgress() : null));

        Assert.Equal(LectioErrorCodes.EmbeddingFailed, ex.Code);
    }

    public static TheoryData<Exception, string, bool> VectorFailures => new()
    {
        { new VectorStoreException("x", new SocketException()), LectioErrorCodes.VectorStoreUnavailable, true },
        { new VectorStoreException("x", new AggregateException(new TimeoutException())), LectioErrorCodes.VectorStoreUnavailable, true },
        { new VectorStoreException("x"), LectioErrorCodes.VectorStoreFailed, false },
    };

    [Theory]
    [MemberData(nameof(VectorFailures), DisableDiscoveryEnumeration = true)]
    public async Task VectorStoreErrors_AreClassified(Exception failure, string code, bool transient)
    {
        _vectors.OnCall = op => ThrowIf(op == "upsert", failure);

        LectioException ex = await Assert.ThrowsAsync<LectioException>(() => IngestAsync());

        Assert.Equal((code, transient, LectioStage.Indexing), (ex.Code, ex.IsTransient, ex.Stage!.Value));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DocumentStoreErrors_HonorDbExceptionTransience_AndCompensate(bool transient)
    {
        _documents.OnCall = (op, _) => ThrowIf(op == "upsert", new InvalidOperationException("x", new FakeDbException(transient)));

        LectioException ex = await Assert.ThrowsAsync<LectioException>(() => IngestAsync());

        Assert.Equal((LectioErrorCodes.DocumentStoreFailed, transient), (ex.Code, ex.IsTransient));
        Assert.Empty(await _vectors.ReadIdsAsync());
    }

    [Fact]
    public async Task LectioAndUsageExceptions_PassThroughUnchanged()
    {
        LectioException typed = new(LectioErrorCodes.VectorStoreFailed, "connector", stage: LectioStage.Deleting);
        foreach (Exception failure in new Exception[] { typed, new NotSupportedException(), new ArgumentException("x") })
        {
            _vectors.OnCall = op => ThrowIf(op == "upsert", failure);
            Assert.Same(failure, await Record.ExceptionAsync(() => IngestAsync()));
        }
    }

    [Fact]
    public async Task EmptyContent_IsRejectedBeforeTouchingExistingVectors()
    {
        await IngestAsync();
        string[] before = await _vectors.ReadIdsAsync();
        _vectors.Calls.Clear();

        _chunkCount = 0;
        LectioException ex = await Assert.ThrowsAsync<LectioException>(() => IngestAsync());

        Assert.Equal(LectioErrorCodes.EmptyContent, ex.Code);
        Assert.Empty(_vectors.Calls);
        Assert.Equal(before, await _vectors.ReadIdsAsync());
        Assert.Equal(10, _documents.Documents["doc"].ChunkIds.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PartialUpsertWithFailedCompensation_IsCleanedByNextIngestOrDelete(bool reingest)
    {
        _chunkCount = 2;
        await IngestAsync();

        // The longer new version writes 5 vectors, then both the upsert and its compensation fail.
        _chunkCount = 8;
        _vectors.FailUpsertAfter = 5;
        _vectors.OnCall = op => ThrowIf(op == "delete" && _vectors.Calls.Contains("upsert"), new TimeoutException());
        _vectors.Calls.Clear();
        await Assert.ThrowsAsync<LectioException>(() => IngestAsync());
        Assert.Equal(5, (await _vectors.ReadIdsAsync()).Length);
        Assert.Equal(2, _documents.Documents["doc"].ChunkIds.Count);

        _vectors.OnCall = null;
        _vectors.FailUpsertAfter = null;
        if (reingest)
        {
            _chunkCount = 1;
            await IngestAsync();
            Assert.Equal(["doc:0"], await _vectors.ReadIdsAsync());
        }
        else
        {
            await CreatePipeline().DeleteDocumentAsync("doc");
            Assert.Empty(await _vectors.ReadIdsAsync());
        }
    }

    [Fact]
    public async Task EnsureCollectionFailure_OnOverwrite_KeepsOldVectors()
    {
        await IngestAsync();
        string[] before = await _vectors.ReadIdsAsync();
        _vectors.Calls.Clear();

        _vectors.OnCall = static op => ThrowIf(op == "ensure", new VectorStoreException("x", new TimeoutException()));
        LectioException ex = await Assert.ThrowsAsync<LectioException>(() => IngestAsync());

        Assert.Equal(LectioErrorCodes.VectorStoreUnavailable, ex.Code);
        Assert.DoesNotContain("delete", _vectors.Calls);
        Assert.Equal(before, await _vectors.ReadIdsAsync());
        Assert.Equal(10, _documents.Documents["doc"].ChunkIds.Count);
    }

    [Fact]
    public async Task InputStreamIoFailure_IsTransientParseFailedAtReading()
    {
        IOException failure = new("connection reset");
        using ThrowingReadStream content = new(failure);
        RecordingProgress progress = new();

        LectioException ex = await Assert.ThrowsAsync<LectioException>(() => CreatePipeline().IngestAsync(
            content,
            new IngestionRequest { DocumentId = "doc", KnowledgeBaseId = "kb", FileName = "a.txt" },
            progress));

        Assert.Equal(LectioErrorCodes.ParseFailed, ex.Code);
        Assert.Equal(LectioStage.Reading, ex.Stage);
        Assert.True(ex.IsTransient);
        Assert.Same(failure, ex.InnerException);
        Assert.All(progress.Reports, static r => Assert.Equal(LectioStage.Reading, r.Stage));
    }

    private sealed class ThrowingReadStream(Exception failure) : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw failure;

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            throw failure;

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public async Task PartialUpsert_IsCompensatedImmediately()
    {
        _vectors.FailUpsertAfter = 5;

        await Assert.ThrowsAsync<LectioException>(() => IngestAsync());

        Assert.Empty(await _vectors.ReadIdsAsync());
    }

    [Fact]
    public async Task WithoutOverwrite_OlderVectorsStayTracked()
    {
        _chunkCount = 3;
        await IngestAsync();
        _chunkCount = 1;
        await IngestAsync(overwrite: false);

        Assert.Equal(["doc:0", "doc:1", "doc:2"], _documents.Documents["doc"].ChunkIds);

        _vectors.OnCall = static op => ThrowIf(op == "get-filter", new NotSupportedException());
        await CreatePipeline().DeleteDocumentAsync("doc");
        Assert.Empty(await _vectors.ReadIdsAsync());
    }

    [Fact]
    public async Task DeleteDocument_WhenVectorDeleteFails_KeepsDocumentSoItCanBeRepeated()
    {
        await IngestAsync();
        _vectors.OnCall = static op => ThrowIf(op == "delete", new VectorStoreException("x", new TimeoutException()));

        LectioException ex = await Assert.ThrowsAsync<LectioException>(() => CreatePipeline().DeleteDocumentAsync("doc"));

        Assert.Equal((LectioErrorCodes.VectorStoreUnavailable, LectioStage.Deleting), (ex.Code, ex.Stage!.Value));
        Assert.True(_documents.Documents.ContainsKey("doc"));
    }

    [Fact]
    public void IngestionOptions_AreValidated()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => CreatePipeline(batchSize: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => CreatePipeline(concurrency: 0));
    }

    private static void ThrowIf(bool condition, Exception exception)
    {
        if (condition)
        {
            throw exception;
        }
    }

    private static void AssertMonotonic(RecordingProgress progress)
    {
        for (int i = 1; i < progress.Reports.Count; i++)
        {
            Assert.True(progress.Reports[i].Percent >= progress.Reports[i - 1].Percent);
            Assert.True(progress.Reports[i].Stage >= progress.Reports[i - 1].Stage);
        }
    }

    private PipelineResult CreateResult(ParseRequest request) => new()
    {
        Document = new ParsedDocument
        {
            FileName = request.FileName,
            FileExtension = ".txt",
            DocumentKind = DocumentKind.Text,
        },
        Chunks =
        [
            .. Enumerable.Range(0, _chunkCount).Select(i => new DocumentChunk
            {
                Index = i,
                Content = $"c-{i}",
                EstimatedTokens = 1,
                Source = new ChunkSourceMetadata { FileName = request.FileName, DocumentKind = DocumentKind.Text },
            }),
        ],
    };

    private LectioIngestionPipeline CreatePipeline(
        IEmbeddingGenerator<string, Embedding<float>>? embedder = null,
        ILectioPipeline? pipeline = null,
        int batchSize = 32,
        int concurrency = 1) => new(
            pipeline ?? new FakeLectioPipeline((_, request, _) => CreateResult(request)),
            embedder ?? new CallbackEmbeddingGenerator((_, _, _) => Task.CompletedTask),
            _vectors,
            _documents,
            new LectioIngestionOptions { ProgressBatchSize = batchSize, ProgressConcurrency = concurrency },
            new LectioVectorStoreOptions { CollectionName = "chunks", VectorDimensions = 2 });

    private async Task<IngestionResult> IngestAsync(
        IEmbeddingGenerator<string, Embedding<float>>? embedder = null,
        IProgress<IngestionProgress>? progress = null,
        int batchSize = 32,
        int concurrency = 1,
        ILectioPipeline? pipeline = null,
        IReadOnlyDictionary<string, object?>? properties = null,
        bool overwrite = true,
        IEmbeddingGenerator<string, Embedding<float>>? embedderOverride = null,
        CancellationToken cancellationToken = default)
    {
        using MemoryStream content = new([1, 2, 3]);
        return await CreatePipeline(embedderOverride ?? embedder, pipeline ?? new CancellablePipeline(CreateResult), batchSize, concurrency).IngestAsync(
            content,
            new IngestionRequest
            {
                DocumentId = "doc",
                KnowledgeBaseId = "kb",
                FileName = "a.txt",
                OverwriteExisting = overwrite,
                EmbeddingProperties = properties,
            },
            progress,
            cancellationToken);
    }

    /// <summary>Implements only the overload without progress, like pipelines written before it existed.</summary>
    private sealed class CancellablePipeline(Func<ParseRequest, PipelineResult> process) : ILectioPipeline
    {
        public Task<PipelineResult> ProcessAsync(
            Stream content,
            ParseRequest request,
            PipelineOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(process(request));
        }

        public Task<ParsedDocument> ParseOnlyAsync(Stream content, ParseRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class ReportingPipeline(
        Func<ParseRequest, PipelineResult> process,
        IReadOnlyList<PipelineProgress> reports) : ILectioPipeline
    {
        public Task<PipelineResult> ProcessAsync(
            Stream content,
            ParseRequest request,
            PipelineOptions? options = null,
            CancellationToken cancellationToken = default) => throw new InvalidOperationException("Progress overload expected.");

        public Task<PipelineResult> ProcessAsync(
            Stream content,
            ParseRequest request,
            PipelineOptions? options,
            IProgress<PipelineProgress>? progress,
            CancellationToken cancellationToken)
        {
            foreach (PipelineProgress report in reports)
            {
                progress!.Report(report);
            }

            return Task.FromResult(process(request));
        }

        public Task<ParsedDocument> ParseOnlyAsync(Stream content, ParseRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class FakeDbException(bool isTransient) : DbException("db")
    {
        public override bool IsTransient => isTransient;
    }
}
