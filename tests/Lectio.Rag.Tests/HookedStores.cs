using System.Linq.Expressions;
using System.Runtime.CompilerServices;

using Lectio.Rag.Abstractions;

using Microsoft.Extensions.VectorData;

namespace Lectio.Rag.Tests;

/// <summary>
/// In-memory vector store whose operations can be intercepted by name to inject failures.
/// Upserts are written record by record so a failure can leave a partial batch behind.
/// </summary>
internal sealed class HookedVectorStore : VectorStore
{
    private readonly InMemoryLectioVectorStore _inner = new();

    public Action<string>? OnCall { get; set; }

    public int? FailUpsertAfter { get; set; }

    public bool IgnoreDeletes { get; set; }

    public List<string> Calls { get; } = [];

    public List<Expression<Func<LectioVectorRecord, bool>>?> SearchFilters { get; } = [];

    public async Task<string[]> ReadIdsAsync(string collectionName = "chunks")
    {
        List<string> ids = [];
        await foreach (LectioVectorRecord record in _inner
                           .GetCollection<string, LectioVectorRecord>(collectionName, LectioVectorRecord.CreateCollectionDefinition(2))
                           .GetAsync(static r => true, 10_000))
        {
            ids.Add(record.Id);
        }

        return [.. ids.Order(StringComparer.Ordinal)];
    }

    public override VectorStoreCollection<TKey, TRecord> GetCollection<TKey, TRecord>(
        string name,
        VectorStoreCollectionDefinition? definition = null) =>
        (VectorStoreCollection<TKey, TRecord>)(object)new HookedCollection(
            this,
            _inner.GetCollection<string, LectioVectorRecord>(name, definition));

    public override VectorStoreCollection<object, Dictionary<string, object?>> GetDynamicCollection(
        string name,
        VectorStoreCollectionDefinition definition) => throw new NotSupportedException();

    public override IAsyncEnumerable<string> ListCollectionNamesAsync(CancellationToken cancellationToken = default) =>
        _inner.ListCollectionNamesAsync(cancellationToken);

    public override Task<bool> CollectionExistsAsync(string name, CancellationToken cancellationToken = default) =>
        _inner.CollectionExistsAsync(name, cancellationToken);

    public override Task EnsureCollectionDeletedAsync(string name, CancellationToken cancellationToken = default) =>
        _inner.EnsureCollectionDeletedAsync(name, cancellationToken);

    public override object? GetService(Type serviceType, object? serviceKey = null) => null;

    private void Enter(string operation)
    {
        Calls.Add(operation);
        OnCall?.Invoke(operation);
    }

    private sealed class HookedCollection(
        HookedVectorStore owner,
        VectorStoreCollection<string, LectioVectorRecord> inner) : VectorStoreCollection<string, LectioVectorRecord>
    {
        public override string Name => inner.Name;

        public override Task<bool> CollectionExistsAsync(CancellationToken cancellationToken = default)
        {
            owner.Enter("exists");
            return inner.CollectionExistsAsync(cancellationToken);
        }

        public override Task EnsureCollectionExistsAsync(CancellationToken cancellationToken = default)
        {
            owner.Enter("ensure");
            return inner.EnsureCollectionExistsAsync(cancellationToken);
        }

        public override Task EnsureCollectionDeletedAsync(CancellationToken cancellationToken = default) =>
            inner.EnsureCollectionDeletedAsync(cancellationToken);

        public override Task<LectioVectorRecord?> GetAsync(
            string key,
            RecordRetrievalOptions? options = null,
            CancellationToken cancellationToken = default) => inner.GetAsync(key, options, cancellationToken);

        public override async IAsyncEnumerable<LectioVectorRecord> GetAsync(
            Expression<Func<LectioVectorRecord, bool>> filter,
            int top,
            FilteredRecordRetrievalOptions<LectioVectorRecord>? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            owner.Enter("get-filter");
            await foreach (LectioVectorRecord record in inner.GetAsync(filter, top, options, cancellationToken))
            {
                yield return record;
            }
        }

        public override Task DeleteAsync(string key, CancellationToken cancellationToken = default) =>
            DeleteAsync([key], cancellationToken);

        public override Task DeleteAsync(IEnumerable<string> keys, CancellationToken cancellationToken = default)
        {
            owner.Enter("delete");
            return owner.IgnoreDeletes ? Task.CompletedTask : inner.DeleteAsync(keys, cancellationToken);
        }

        public override Task UpsertAsync(LectioVectorRecord record, CancellationToken cancellationToken = default) =>
            UpsertAsync([record], cancellationToken);

        public override async Task UpsertAsync(
            IEnumerable<LectioVectorRecord> records,
            CancellationToken cancellationToken = default)
        {
            owner.Enter("upsert");
            int written = 0;
            foreach (LectioVectorRecord record in records)
            {
                if (written++ == owner.FailUpsertAfter)
                {
                    throw new VectorStoreException("Simulated partial upsert.");
                }

                await inner.UpsertAsync(record, cancellationToken);
            }
        }

        public override async IAsyncEnumerable<VectorSearchResult<LectioVectorRecord>> SearchAsync<TInput>(
            TInput searchValue,
            int top,
            VectorSearchOptions<LectioVectorRecord>? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            owner.Enter("search");
            owner.SearchFilters.Add(options?.Filter);
            await foreach (VectorSearchResult<LectioVectorRecord> result in inner.SearchAsync(searchValue, top, options, cancellationToken))
            {
                yield return result;
            }
        }

        public override object? GetService(Type serviceType, object? serviceKey = null) => null;
    }
}

/// <summary>
/// Minimal document store supporting knowledge base operations, with injectable failures.
/// </summary>
internal sealed class HookedDocumentStore : IDocumentStore
{
    public Dictionary<string, (StoredDocumentRecord Document, IReadOnlyList<string> ChunkIds)> Documents { get; } =
        new(StringComparer.Ordinal);

    public Action<string, string>? OnCall { get; set; }

    public bool IgnoreDeletes { get; set; }

    public void Add(string documentId, string knowledgeBaseId, params string[] chunkIds) =>
        Documents[documentId] = (
            new StoredDocumentRecord
            {
                DocumentId = documentId,
                KnowledgeBaseId = knowledgeBaseId,
                FileName = "a.txt",
                FileExtension = ".txt",
                DocumentKind = Lectio.Abstractions.DocumentKind.Text,
                ChunkCount = chunkIds.Length,
            },
            chunkIds);

    public Task UpsertDocumentAsync(
        StoredDocumentRecord document,
        IReadOnlyList<StoredSectionRecord> sections,
        IReadOnlyList<string> chunkIds,
        CancellationToken cancellationToken = default)
    {
        OnCall?.Invoke("upsert", document.DocumentId);
        Documents[document.DocumentId] = (document, chunkIds);
        return Task.CompletedTask;
    }

    public Task<StoredDocumentRecord?> GetDocumentAsync(string documentId, CancellationToken cancellationToken = default) =>
        Task.FromResult(Documents.TryGetValue(documentId, out var entry) ? entry.Document : null);

    public Task<StoredSectionRecord?> GetSectionAsync(
        string documentId,
        string pageOrSheetKey,
        CancellationToken cancellationToken = default) => Task.FromResult<StoredSectionRecord?>(null);

    public Task DeleteDocumentAsync(string documentId, CancellationToken cancellationToken = default)
    {
        OnCall?.Invoke("delete", documentId);
        if (!IgnoreDeletes)
        {
            Documents.Remove(documentId);
        }

        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<StoredKnowledgeBaseSummary>> ListKnowledgeBasesAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<StoredKnowledgeBaseSummary>>([]);

    public Task<IReadOnlyList<string>> GetChunkIdsByDocumentAsync(string documentId, CancellationToken cancellationToken = default)
    {
        OnCall?.Invoke("chunk-ids", documentId);
        return Task.FromResult(Documents.TryGetValue(documentId, out var entry) ? entry.ChunkIds : []);
    }

    public Task<IReadOnlyList<StoredDocumentRecord>> ListDocumentsAsync(
        string knowledgeBaseId,
        int skip = 0,
        int take = 100,
        CancellationToken cancellationToken = default)
    {
        OnCall?.Invoke("list", knowledgeBaseId);
        return Task.FromResult<IReadOnlyList<StoredDocumentRecord>>(
        [
            .. Documents.Values
                .Select(static e => e.Document)
                .Where(d => d.KnowledgeBaseId == knowledgeBaseId)
                .OrderBy(static d => d.DocumentId, StringComparer.Ordinal)
                .Skip(skip)
                .Take(take),
        ]);
    }

    public Task<int> DeleteKnowledgeBaseAsync(string knowledgeBaseId, CancellationToken cancellationToken = default)
    {
        OnCall?.Invoke("delete-kb", knowledgeBaseId);
        string[] ids = [.. Documents.Where(d => d.Value.Document.KnowledgeBaseId == knowledgeBaseId).Select(static d => d.Key)];
        foreach (string id in ids)
        {
            Documents.Remove(id);
        }

        return Task.FromResult(ids.Length);
    }
}

/// <summary>
/// Embedding generator driven by an asynchronous callback.
/// </summary>
internal sealed class CallbackEmbeddingGenerator(
    Func<IReadOnlyList<string>, Microsoft.Extensions.AI.EmbeddingGenerationOptions?, CancellationToken, Task> onCall)
    : Microsoft.Extensions.AI.IEmbeddingGenerator<string, Microsoft.Extensions.AI.Embedding<float>>
{
    private int _callCount;

    public int CallCount => Volatile.Read(ref _callCount);

    public async Task<Microsoft.Extensions.AI.GeneratedEmbeddings<Microsoft.Extensions.AI.Embedding<float>>> GenerateAsync(
        IEnumerable<string> values,
        Microsoft.Extensions.AI.EmbeddingGenerationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        string[] inputs = [.. values];
        Interlocked.Increment(ref _callCount);
        await onCall(inputs, options, cancellationToken);

        // The numeric suffix of the text becomes the vector, making ordering observable.
        return new(inputs.Select(static i => new Microsoft.Extensions.AI.Embedding<float>(
            new[] { 1f, float.TryParse(i.Split('-')[^1], out float n) ? n : 0f })))
        {
            Usage = new() { InputTokenCount = inputs.Length, TotalTokenCount = inputs.Length },
        };
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose()
    {
    }
}

/// <summary>
/// Synchronous progress receiver (<see cref="Progress{T}"/> would post to the thread pool and lose ordering).
/// </summary>
internal sealed class RecordingProgress(Action<IngestionProgress>? onReport = null) : IProgress<IngestionProgress>
{
    private int _active;

    public List<IngestionProgress> Reports { get; } = [];

    public bool Overlapped { get; private set; }

    public void Report(IngestionProgress value)
    {
        if (Interlocked.Increment(ref _active) != 1)
        {
            Overlapped = true;
        }

        Reports.Add(value);
        try
        {
            onReport?.Invoke(value);
        }
        finally
        {
            Interlocked.Decrement(ref _active);
        }
    }
}
