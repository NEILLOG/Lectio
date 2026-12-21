using Lectio.Rag;

using Milvus.Client;

namespace Lectio.Rag.Milvus.Tests;

/// <summary>Scriptable in-process gateway recording every call.</summary>
internal sealed class FakeMilvusGateway : IMilvusGateway
{
    public List<string> Calls { get; } = [];

    public bool Exists { get; set; } = true;

    public bool Loaded { get; set; } = true;

    public CollectionSchema? Schema { get; set; }

    public Dictionary<string, string>? Index { get; set; }

    public (IndexType Index, SimilarityMetricType Metric, IDictionary<string, string> Parameters)? CreatedIndex { get; private set; }

    public List<IReadOnlyList<FieldData>> Upserts { get; } = [];

    public List<string> DeleteExpressions { get; } = [];

    public List<(string Expression, QueryParameters Parameters)> Queries { get; } = [];

    public List<(string? Expression, int Limit, SimilarityMetricType Metric, SearchParameters Parameters)> Searches { get; } = [];

    public IReadOnlyList<FieldData> QueryResult { get; set; } = [];

    public MilvusSearchPage SearchResult { get; set; } = new([], [], []);

    /// <summary>Invoked before each call with its name; throw or delay to simulate failures.</summary>
    public Func<string, CancellationToken, Task>? OnCall { get; set; }

    public Action<IReadOnlyList<FieldData>>? OnUpsert { get; set; }

    public Action<string>? OnDelete { get; set; }

    public Func<string, QueryParameters, IReadOnlyList<FieldData>>? OnQuery { get; set; }

    public Func<string?, ReadOnlyMemory<float>, int, MilvusSearchPage>? OnSearch { get; set; }

    public bool Disposed { get; private set; }

    public async Task<bool> HasCollectionAsync(string collection, CancellationToken cancellationToken)
    {
        await Record("has", cancellationToken);
        return Exists;
    }

    public async Task<IReadOnlyList<string>> ListCollectionsAsync(CancellationToken cancellationToken)
    {
        await Record("list", cancellationToken);
        return ["a", "b"];
    }

    public async Task CreateCollectionAsync(string collection, CollectionSchema schema, CancellationToken cancellationToken)
    {
        await Record("create", cancellationToken);
        Exists = true;
        Schema = schema;
    }

    public async Task<CollectionSchema> DescribeCollectionAsync(string collection, CancellationToken cancellationToken)
    {
        await Record("describe", cancellationToken);
        return Schema!;
    }

    public async Task DropCollectionAsync(string collection, CancellationToken cancellationToken)
    {
        await Record("drop", cancellationToken);
        Exists = false;
    }

    public async Task<IReadOnlyList<IReadOnlyDictionary<string, string>>> DescribeIndexesAsync(
        string collection, string field, CancellationToken cancellationToken)
    {
        await Record("describe-index", cancellationToken);
        return Index is null ? throw new MilvusException(MilvusErrorCode.IndexNotFound, "no index") : [Index];
    }

    public async Task CreateIndexAsync(
        string collection, string field, IndexType index, SimilarityMetricType metric, IDictionary<string, string> parameters, CancellationToken cancellationToken)
    {
        await Record("create-index", cancellationToken);
        CreatedIndex = (index, metric, parameters);
    }

    public async Task LoadAsync(string collection, CancellationToken cancellationToken)
    {
        await Record("load", cancellationToken);
        Loaded = true;
    }

    public async Task<long> GetLoadingProgressAsync(string collection, CancellationToken cancellationToken)
    {
        await Record("progress", cancellationToken);
        return Loaded ? 100 : throw NotLoaded();
    }

    public async Task UpsertAsync(string collection, IReadOnlyList<FieldData> fields, CancellationToken cancellationToken)
    {
        await Record("upsert", cancellationToken);
        Upserts.Add(fields);
        OnUpsert?.Invoke(fields);
    }

    public async Task DeleteAsync(string collection, string expression, CancellationToken cancellationToken)
    {
        await Record("delete", cancellationToken);
        DeleteExpressions.Add(expression);
        OnDelete?.Invoke(expression);
    }

    public async Task<IReadOnlyList<FieldData>> QueryAsync(
        string collection, string expression, QueryParameters parameters, CancellationToken cancellationToken)
    {
        await Record("query", cancellationToken);
        Queries.Add((expression, parameters));
        return !Loaded ? throw NotLoaded() : OnQuery?.Invoke(expression, parameters) ?? QueryResult;
    }

    public async Task<MilvusSearchPage> SearchAsync(
        string collection, string field, ReadOnlyMemory<float> vector, SimilarityMetricType metric, int limit, SearchParameters parameters, CancellationToken cancellationToken)
    {
        await Record("search", cancellationToken);
        Searches.Add((parameters.Expression, limit, metric, parameters));
        return !Loaded ? throw NotLoaded() : OnSearch?.Invoke(parameters.Expression, vector, limit) ?? SearchResult;
    }

    public void Dispose() => Disposed = true;

    private static MilvusException NotLoaded() => new((MilvusErrorCode)101, "collection not loaded");

    private Task Record(string name, CancellationToken cancellationToken)
    {
        Calls.Add(name);
        return OnCall?.Invoke(name, cancellationToken) ?? Task.CompletedTask;
    }
}
