using System.Runtime.CompilerServices;

using Lectio.Abstractions;
using Lectio.Rag.Abstractions;

using Microsoft.Extensions.Options;
using Microsoft.Extensions.VectorData;

using Milvus.Client;

namespace Lectio.Rag;

/// <summary>
/// <see cref="VectorStore"/> for <see cref="LectioVectorRecord"/> backed by Milvus 2.4 or later through <c>Milvus.Client</c>.
/// </summary>
/// <remarks>
/// Only <c>VectorStoreCollection&lt;string, LectioVectorRecord&gt;</c> is supported. The connection is opened on first use.
/// Server failures are raised as <see cref="LectioException"/> with <see cref="LectioErrorCodes.VectorStoreUnavailable"/>
/// or <see cref="LectioErrorCodes.VectorStoreFailed"/>. Instances are thread-safe and intended to be singletons.
/// </remarks>
public sealed class LectioMilvusVectorStore : VectorStore
{
    internal const string SystemName = "milvus";

    private readonly MilvusConnection _connection;
    private readonly VectorStoreMetadata _metadata;

    /// <summary>
    /// Initializes a new instance of <see cref="LectioMilvusVectorStore"/> using <see cref="IOptions{TOptions}"/>.
    /// </summary>
    /// <param name="options">Connection and schema settings.</param>
    public LectioMilvusVectorStore(IOptions<MilvusVectorStoreOptions> options)
        : this((options ?? throw new ArgumentNullException(nameof(options))).Value)
    {
    }

    /// <summary>
    /// Initializes a new instance of <see cref="LectioMilvusVectorStore"/>.
    /// </summary>
    /// <param name="options">Connection and schema settings.</param>
    public LectioMilvusVectorStore(MilvusVectorStoreOptions options)
        : this(options, gatewayFactory: null)
    {
    }

    internal LectioMilvusVectorStore(MilvusVectorStoreOptions options, Func<IMilvusGateway>? gatewayFactory)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();

        _connection = new MilvusConnection(options, gatewayFactory ?? (() => new MilvusClientGateway(options)));
        _metadata = new VectorStoreMetadata
        {
            VectorStoreSystemName = SystemName,
            VectorStoreName = options.Database,
        };
    }

    /// <inheritdoc />
    /// <exception cref="NotSupportedException">The key or record type is not supported.</exception>
    public override VectorStoreCollection<TKey, TRecord> GetCollection<TKey, TRecord>(
        string name,
        VectorStoreCollectionDefinition? definition = null)
    {
        _connection.ThrowIfDisposed();
        ValidateCollectionName(name);

        if (typeof(TKey) != typeof(string) || typeof(TRecord) != typeof(LectioVectorRecord))
        {
            throw new NotSupportedException(
                $"{nameof(LectioMilvusVectorStore)} only supports string keys and {nameof(LectioVectorRecord)} records.");
        }

        return (VectorStoreCollection<TKey, TRecord>)(object)new LectioMilvusVectorStoreCollection(_connection, name, definition);
    }

    /// <inheritdoc />
    /// <exception cref="NotSupportedException">Always thrown; dynamic collections are not supported.</exception>
    public override VectorStoreCollection<object, Dictionary<string, object?>> GetDynamicCollection(
        string name,
        VectorStoreCollectionDefinition definition) =>
        throw new NotSupportedException($"{nameof(LectioMilvusVectorStore)} does not support dynamic collections.");

    /// <inheritdoc />
    public override async IAsyncEnumerable<string> ListCollectionNamesAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        IReadOnlyList<string> names = await _connection
            .RunAsync(LectioStage.Indexing, "list collections", static (g, ct) => g.ListCollectionsAsync(ct), cancellationToken)
            .ConfigureAwait(false);

        foreach (string name in names)
        {
            yield return name;
        }
    }

    /// <inheritdoc />
    public override Task<bool> CollectionExistsAsync(string name, CancellationToken cancellationToken = default)
    {
        ValidateCollectionName(name);
        return ExistsAsync(_connection, name, LectioStage.Indexing, cancellationToken);
    }

    /// <inheritdoc />
    public override Task EnsureCollectionDeletedAsync(string name, CancellationToken cancellationToken = default)
    {
        ValidateCollectionName(name);
        return EnsureDeletedAsync(_connection, name, cancellationToken);
    }

    /// <inheritdoc />
    public override object? GetService(Type serviceType, object? serviceKey = null)
    {
        ArgumentNullException.ThrowIfNull(serviceType);

        return serviceKey is not null ? null
            : serviceType == typeof(VectorStoreMetadata) ? _metadata
            : serviceType.IsInstanceOfType(this) ? this
            : null;
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _connection.Dispose();
        }

        base.Dispose(disposing);
    }

    internal static Task<bool> ExistsAsync(
        MilvusConnection connection, string name, LectioStage stage, CancellationToken cancellationToken) =>
        connection.RunAsync(stage, "collection lookup", (g, ct) => g.HasCollectionAsync(name, ct), cancellationToken);

    internal static async Task EnsureDeletedAsync(MilvusConnection connection, string name, CancellationToken cancellationToken)
    {
        connection.ForgetCollection(name);
        if (!await ExistsAsync(connection, name, LectioStage.Deleting, cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        await connection.RunAsync(
            LectioStage.Deleting,
            "drop collection",
            async (g, ct) =>
            {
                try
                {
                    await g.DropCollectionAsync(name, ct).ConfigureAwait(false);
                }
                catch (MilvusException ex) when (ex.ErrorCode == MilvusErrorCode.CollectionNotFound)
                {
                    // Dropped concurrently.
                }
            },
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Applies Milvus naming rules up front so a bad name is an argument error, not a server failure.</summary>
    private static void ValidateCollectionName(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        if (name.Length > 255
            || char.IsAsciiDigit(name[0])
            || !name.All(static c => char.IsAsciiLetterOrDigit(c) || c == '_'))
        {
            throw new ArgumentException(
                "Milvus collection names must start with an ASCII letter or underscore, contain only ASCII letters, digits, and underscores, and be at most 255 characters long.",
                nameof(name));
        }
    }
}
