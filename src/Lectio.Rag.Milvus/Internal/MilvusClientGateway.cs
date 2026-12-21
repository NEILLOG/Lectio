using System.Net.Http;

using Grpc.Net.Client;

using Milvus.Client;

namespace Lectio.Rag;

internal sealed class MilvusClientGateway : IMilvusGateway
{
    // Matches the proxy's default serverMaxSendSize; gRPC's 4 MB client default is too small for pages of text chunks.
    private const int MaxReceiveMessageBytes = 256 * 1024 * 1024;

    private readonly GrpcChannel _channel;
    private readonly MilvusClient _client;

    public MilvusClientGateway(MilvusVectorStoreOptions options)
    {
        Uri endpoint = new UriBuilder(options.UseSsl ? Uri.UriSchemeHttps : Uri.UriSchemeHttp, options.Host, options.Port).Uri;

        // No logger factory is supplied: Milvus.Client logs whole requests, including document content.
        _channel = GrpcChannel.ForAddress(endpoint, new GrpcChannelOptions
        {
            MaxReceiveMessageSize = MaxReceiveMessageBytes,
            DisposeHttpClient = true,
            HttpHandler = new SocketsHttpHandler
            {
                KeepAlivePingDelay = TimeSpan.FromSeconds(10),
                KeepAlivePingTimeout = TimeSpan.FromSeconds(5),
                KeepAlivePingPolicy = HttpKeepAlivePingPolicy.Always,
            },
        });

        string? database = string.IsNullOrWhiteSpace(options.Database) ? null : options.Database;
        _client = !string.IsNullOrEmpty(options.Token)
            ? new MilvusClient(_channel, apiKey: options.Token, database: database)
            : !string.IsNullOrEmpty(options.Username)
                ? new MilvusClient(_channel, options.Username, options.Password!, database)
                : new MilvusClient(_channel, database: database);
    }

    public Task<bool> HasCollectionAsync(string collection, CancellationToken cancellationToken) =>
        _client.HasCollectionAsync(collection, cancellationToken: cancellationToken);

    public async Task<IReadOnlyList<string>> ListCollectionsAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<MilvusCollectionInfo> collections =
            await _client.ListCollectionsAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        return collections.Select(static c => c.Name).ToArray();
    }

    public Task CreateCollectionAsync(string collection, CollectionSchema schema, CancellationToken cancellationToken) =>
        _client.CreateCollectionAsync(collection, schema, ConsistencyLevel.Strong, cancellationToken: cancellationToken);

    public async Task<CollectionSchema> DescribeCollectionAsync(string collection, CancellationToken cancellationToken)
    {
        MilvusCollectionDescription description =
            await _client.GetCollection(collection).DescribeAsync(cancellationToken).ConfigureAwait(false);
        return description.Schema;
    }

    public Task DropCollectionAsync(string collection, CancellationToken cancellationToken) =>
        _client.GetCollection(collection).DropAsync(cancellationToken);

    public async Task<IReadOnlyList<IReadOnlyDictionary<string, string>>> DescribeIndexesAsync(
        string collection, string field, CancellationToken cancellationToken)
    {
        IList<MilvusIndexInfo> indexes =
            await _client.GetCollection(collection).DescribeIndexAsync(field, cancellationToken: cancellationToken).ConfigureAwait(false);
        return indexes.Where(i => i.FieldName == field).Select(static i => new Dictionary<string, string>(i.Params)).ToArray();
    }

    public Task CreateIndexAsync(
        string collection, string field, IndexType index, SimilarityMetricType metric, IDictionary<string, string> parameters, CancellationToken cancellationToken) =>
        _client.GetCollection(collection).CreateIndexAsync(field, index, metric, extraParams: parameters, cancellationToken: cancellationToken);

    public Task LoadAsync(string collection, CancellationToken cancellationToken) =>
        _client.GetCollection(collection).LoadAsync(cancellationToken: cancellationToken);

    public Task<long> GetLoadingProgressAsync(string collection, CancellationToken cancellationToken) =>
        _client.GetCollection(collection).GetLoadingProgressAsync(cancellationToken: cancellationToken);

    public Task UpsertAsync(string collection, IReadOnlyList<FieldData> fields, CancellationToken cancellationToken) =>
        _client.GetCollection(collection).UpsertAsync(fields, cancellationToken: cancellationToken);

    public Task DeleteAsync(string collection, string expression, CancellationToken cancellationToken) =>
        _client.GetCollection(collection).DeleteAsync(expression, cancellationToken: cancellationToken);

    public Task<IReadOnlyList<FieldData>> QueryAsync(
        string collection, string expression, QueryParameters parameters, CancellationToken cancellationToken) =>
        _client.GetCollection(collection).QueryAsync(expression, parameters, cancellationToken);

    public async Task<MilvusSearchPage> SearchAsync(
        string collection, string field, ReadOnlyMemory<float> vector, SimilarityMetricType metric, int limit, SearchParameters parameters, CancellationToken cancellationToken)
    {
        SearchResults results = await _client.GetCollection(collection)
            .SearchAsync<float>(field, [vector], metric, limit, parameters, cancellationToken)
            .ConfigureAwait(false);
        return new MilvusSearchPage(results.Ids.StringIds ?? [], results.Scores, results.FieldsData);
    }

    public void Dispose()
    {
        _client.Dispose();
        _channel.Dispose();
    }
}
