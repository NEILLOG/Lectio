using Microsoft.Extensions.VectorData;

using Milvus.Client;

namespace Lectio.Rag;

/// <summary>
/// Connection, schema, and request settings for <see cref="LectioMilvusVectorStore"/>.
/// Validated when the store is constructed.
/// </summary>
public sealed class MilvusVectorStoreOptions
{
    internal const int MaxVarCharLength = 65_535;
    internal const int MaxResultWindow = 16_384;

    /// <summary>
    /// Gets or sets the Milvus host name or IP address, without scheme or port. Required.
    /// </summary>
    public string Host { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the Milvus gRPC port. Defaults to <c>19530</c>.
    /// </summary>
    public int Port { get; set; } = 19530;

    /// <summary>
    /// Gets or sets a value indicating whether to connect over TLS. Defaults to <see langword="false"/>.
    /// </summary>
    public bool UseSsl { get; set; }

    /// <summary>
    /// Gets or sets the Milvus database name; when <see langword="null"/>, the server default database is used.
    /// </summary>
    public string? Database { get; set; }

    /// <summary>
    /// Gets or sets the user name. Must be set together with <see cref="Password"/>; mutually exclusive with <see cref="Token"/>.
    /// </summary>
    public string? Username { get; set; }

    /// <summary>
    /// Gets or sets the password. Must be set together with <see cref="Username"/>.
    /// </summary>
    public string? Password { get; set; }

    /// <summary>
    /// Gets or sets an API key or <c>username:password</c> token. Mutually exclusive with <see cref="Username"/>.
    /// </summary>
    public string? Token { get; set; }

    /// <summary>
    /// Gets or sets the <see cref="Microsoft.Extensions.VectorData.DistanceFunction"/> name used when the collection
    /// definition does not specify one. Supported: cosine similarity/distance, (negative) dot product, and
    /// Euclidean (squared) distance. Defaults to <see cref="Microsoft.Extensions.VectorData.DistanceFunction.CosineSimilarity"/>.
    /// </summary>
    public string DistanceFunction { get; set; } = Microsoft.Extensions.VectorData.DistanceFunction.CosineSimilarity;

    /// <summary>
    /// Gets or sets the <see cref="Microsoft.Extensions.VectorData.IndexKind"/> name used when the collection definition
    /// does not specify one. Supported: <see cref="Microsoft.Extensions.VectorData.IndexKind.Hnsw"/> (default) and
    /// <see cref="Microsoft.Extensions.VectorData.IndexKind.Flat"/>.
    /// </summary>
    public string IndexKind { get; set; } = Microsoft.Extensions.VectorData.IndexKind.Hnsw;

    /// <summary>
    /// Gets or sets the HNSW <c>M</c> build parameter (2 to 2048). Defaults to <c>16</c>.
    /// </summary>
    public int HnswM { get; set; } = 16;

    /// <summary>
    /// Gets or sets the HNSW <c>efConstruction</c> build parameter. Defaults to <c>200</c>.
    /// </summary>
    public int HnswEfConstruction { get; set; } = 200;

    /// <summary>
    /// Gets or sets the minimum HNSW <c>ef</c> search parameter. It is raised automatically to the number of
    /// requested candidates, which Milvus requires. Defaults to <c>64</c>.
    /// </summary>
    public int HnswEfSearch { get; set; } = 64;

    /// <summary>
    /// Gets or sets the maximum UTF-8 byte length of identifier-like fields (record, document, and knowledge base
    /// identifiers, file name, document kind, sheet name) in newly created collections. Defaults to <c>1024</c>.
    /// </summary>
    public int MaxIdentifierLength { get; set; } = 1024;

    /// <summary>
    /// Gets or sets the maximum UTF-8 byte length of text fields (content, context header, heading path JSON,
    /// metadata JSON) in newly created collections. Defaults to <c>65535</c>, the Milvus limit.
    /// </summary>
    public int MaxTextLength { get; set; } = MaxVarCharLength;

    /// <summary>
    /// Gets or sets the maximum number of records or keys per request (1 to 16384). Upserts are split further
    /// when records are large. Defaults to <c>500</c>.
    /// </summary>
    public int BatchSize { get; set; } = 500;

    /// <summary>
    /// Gets or sets the consistency level of vector searches. Defaults to <see cref="Milvus.Client.ConsistencyLevel.Strong"/>
    /// so completed writes and deletes are visible immediately. Record retrieval always uses strong consistency.
    /// <see cref="Milvus.Client.ConsistencyLevel.Customized"/> is not supported.
    /// </summary>
    public ConsistencyLevel SearchConsistencyLevel { get; set; } = ConsistencyLevel.Strong;

    /// <summary>
    /// Gets or sets the timeout of each individual Milvus request. Defaults to 60 seconds.
    /// </summary>
    public TimeSpan RequestTimeout { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Gets or sets how long to wait for a collection to finish loading into memory. Defaults to 5 minutes.
    /// </summary>
    public TimeSpan LoadTimeout { get; set; } = TimeSpan.FromMinutes(5);

    internal void Validate()
    {
        // Messages name the option only: values may be credentials.
        if (Uri.CheckHostName(Host) == UriHostNameType.Unknown)
        {
            throw new ArgumentException("Host must be a host name or IP address without scheme, port, or path.", nameof(Host));
        }

        ThrowIfOutOfRange(Port, 1, 65_535, nameof(Port));

        bool hasUsername = !string.IsNullOrEmpty(Username);
        if (hasUsername != !string.IsNullOrEmpty(Password))
        {
            throw new ArgumentException("Username and Password must be specified together.", nameof(Username));
        }

        if (hasUsername && !string.IsNullOrEmpty(Token))
        {
            throw new ArgumentException("Specify either Token or Username and Password, not both.", nameof(Token));
        }

        _ = VectorSettings.Resolve(DistanceFunction, IndexKind);

        ThrowIfOutOfRange(HnswM, 2, 2048, nameof(HnswM));
        ThrowIfOutOfRange(HnswEfConstruction, 1, int.MaxValue, nameof(HnswEfConstruction));
        ThrowIfOutOfRange(HnswEfSearch, 1, 32_768, nameof(HnswEfSearch));
        ThrowIfOutOfRange(MaxIdentifierLength, 1, MaxVarCharLength, nameof(MaxIdentifierLength));
        ThrowIfOutOfRange(MaxTextLength, 1, MaxVarCharLength, nameof(MaxTextLength));
        ThrowIfOutOfRange(BatchSize, 1, MaxResultWindow, nameof(BatchSize));

        if (SearchConsistencyLevel is not (ConsistencyLevel.Strong or ConsistencyLevel.Session
            or ConsistencyLevel.BoundedStaleness or ConsistencyLevel.Eventually))
        {
            throw new ArgumentOutOfRangeException(nameof(SearchConsistencyLevel), "The consistency level is not supported.");
        }

        ThrowIfInvalidTimeout(RequestTimeout, nameof(RequestTimeout));
        ThrowIfInvalidTimeout(LoadTimeout, nameof(LoadTimeout));
    }

    private static void ThrowIfOutOfRange(int value, int min, int max, string name)
    {
        if (value < min || value > max)
        {
            throw new ArgumentOutOfRangeException(name, value, $"{name} must be between {min} and {max}.");
        }
    }

    private static void ThrowIfInvalidTimeout(TimeSpan value, string name)
    {
        // CancellationTokenSource.CancelAfter rejects larger values.
        if (value <= TimeSpan.Zero || value.TotalMilliseconds > int.MaxValue)
        {
            throw new ArgumentOutOfRangeException(name, value, $"{name} must be positive and at most {int.MaxValue} milliseconds.");
        }
    }
}
