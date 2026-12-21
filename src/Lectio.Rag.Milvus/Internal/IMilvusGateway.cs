using Milvus.Client;

namespace Lectio.Rag;

internal sealed record MilvusSearchPage(IReadOnlyList<string> Ids, IReadOnlyList<float> Scores, IReadOnlyList<FieldData> Fields);

/// <summary>The Milvus calls the store needs, isolated so collection logic is testable without a server.</summary>
internal interface IMilvusGateway : IDisposable
{
    Task<bool> HasCollectionAsync(string collection, CancellationToken cancellationToken);

    Task<IReadOnlyList<string>> ListCollectionsAsync(CancellationToken cancellationToken);

    Task CreateCollectionAsync(string collection, CollectionSchema schema, CancellationToken cancellationToken);

    Task<CollectionSchema> DescribeCollectionAsync(string collection, CancellationToken cancellationToken);

    Task DropCollectionAsync(string collection, CancellationToken cancellationToken);

    /// <summary>Returns the parameters of each index on the field; throws <see cref="MilvusErrorCode.IndexNotFound"/> when none exists.</summary>
    Task<IReadOnlyList<IReadOnlyDictionary<string, string>>> DescribeIndexesAsync(string collection, string field, CancellationToken cancellationToken);

    Task CreateIndexAsync(string collection, string field, IndexType index, SimilarityMetricType metric, IDictionary<string, string> parameters, CancellationToken cancellationToken);

    Task LoadAsync(string collection, CancellationToken cancellationToken);

    Task<long> GetLoadingProgressAsync(string collection, CancellationToken cancellationToken);

    Task UpsertAsync(string collection, IReadOnlyList<FieldData> fields, CancellationToken cancellationToken);

    Task DeleteAsync(string collection, string expression, CancellationToken cancellationToken);

    Task<IReadOnlyList<FieldData>> QueryAsync(string collection, string expression, QueryParameters parameters, CancellationToken cancellationToken);

    Task<MilvusSearchPage> SearchAsync(string collection, string field, ReadOnlyMemory<float> vector, SimilarityMetricType metric, int limit, SearchParameters parameters, CancellationToken cancellationToken);
}
