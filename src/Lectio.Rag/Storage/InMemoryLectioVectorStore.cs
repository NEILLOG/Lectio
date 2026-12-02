using System.Collections.Concurrent;
using System.Runtime.CompilerServices;

using Microsoft.Extensions.VectorData;

namespace Lectio.Rag;

/// <summary>
/// Thread-safe, zero-external-dependency in-memory <see cref="VectorStore"/> implementation
/// supporting dynamic collection definitions, similarity/distance metrics, and LINQ predicate filtering.
/// </summary>
public sealed class InMemoryLectioVectorStore : VectorStore
{
    private readonly ConcurrentDictionary<string, InMemoryCollectionState> _collections = new(StringComparer.Ordinal);
    private readonly VectorStoreMetadata _metadata = new()
    {
        VectorStoreSystemName = "lectio.inmemory",
        VectorStoreName = nameof(InMemoryLectioVectorStore),
    };

    private int _disposed;

    /// <inheritdoc />
    public override VectorStoreCollection<TKey, TRecord> GetCollection<TKey, TRecord>(
        string name,
        VectorStoreCollectionDefinition? definition = null)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        return new InMemoryLectioVectorStoreCollection<TKey, TRecord>(
            this,
            name,
            definition);
    }

    /// <inheritdoc />
    public override VectorStoreCollection<object, Dictionary<string, object?>> GetDynamicCollection(
        string name,
        VectorStoreCollectionDefinition definition)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(definition);

        return new InMemoryLectioVectorStoreCollection<object, Dictionary<string, object?>>(
            this,
            name,
            definition);
    }

    /// <inheritdoc />
    public override async IAsyncEnumerable<string> ListCollectionNamesAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        cancellationToken.ThrowIfCancellationRequested();

        foreach (KeyValuePair<string, InMemoryCollectionState> entry in _collections)
        {
            if (entry.Value.Exists)
            {
                yield return entry.Key;
            }
        }

        await Task.CompletedTask.ConfigureAwait(false);
    }

    /// <inheritdoc />
    public override Task<bool> CollectionExistsAsync(
        string name,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        bool exists = _collections.TryGetValue(name, out InMemoryCollectionState? state) && state.Exists;
        return Task.FromResult(exists);
    }

    /// <inheritdoc />
    public override Task EnsureCollectionDeletedAsync(
        string name,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        if (_collections.TryRemove(name, out InMemoryCollectionState? removed))
        {
            removed.Clear();
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public override object? GetService(Type serviceType, object? serviceKey = null)
    {
        ArgumentNullException.ThrowIfNull(serviceType);

        if (serviceKey is not null)
        {
            return null;
        }

        if (serviceType == typeof(VectorStoreMetadata))
        {
            return _metadata;
        }

        return serviceType.IsInstanceOfType(this) ? this : null;
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing && Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _collections.Clear();
        }

        base.Dispose(disposing);
    }

    internal InMemoryCollectionState GetOrCreateCollectionState(string name, bool markExists)
    {
        InMemoryCollectionState state = _collections.GetOrAdd(name, static _ => new InMemoryCollectionState());
        if (markExists)
        {
            state.Exists = true;
        }

        return state;
    }

    internal bool TryGetCollectionState(string name, out InMemoryCollectionState? state)
    {
        return _collections.TryGetValue(name, out state);
    }

    internal sealed class InMemoryCollectionState
    {
        public ConcurrentDictionary<object, object> Records { get; } = new();

        public volatile bool Exists;

        public void Clear()
        {
            Exists = false;
            Records.Clear();
        }
    }
}
