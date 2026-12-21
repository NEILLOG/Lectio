using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;

using Lectio.Rag.Abstractions;

using Microsoft.Extensions.AI;
using Microsoft.Extensions.VectorData;

namespace Lectio.Rag;

/// <summary>
/// Thread-safe in-memory <see cref="VectorStoreCollection{TKey, TRecord}"/> implementation backing
/// <see cref="InMemoryLectioVectorStore"/>.
/// </summary>
/// <typeparam name="TKey">Record key type.</typeparam>
/// <typeparam name="TRecord">Record model type.</typeparam>
public sealed class InMemoryLectioVectorStoreCollection<TKey, TRecord> : VectorStoreCollection<TKey, TRecord>
    where TKey : notnull
    where TRecord : class
{
    private readonly InMemoryLectioVectorStore _store;
    private readonly string _name;
    private readonly VectorStoreCollectionDefinition? _definition;
    private readonly VectorStoreCollectionMetadata _metadata;
    private readonly RecordSchema _schema;

    internal InMemoryLectioVectorStoreCollection(
        InMemoryLectioVectorStore store,
        string name,
        VectorStoreCollectionDefinition? definition)
    {
        _store = store;
        _name = name;
        _definition = definition;
        _schema = RecordSchema.Resolve<TRecord>(definition);
        _metadata = new VectorStoreCollectionMetadata
        {
            VectorStoreSystemName = "lectio.inmemory",
            VectorStoreName = nameof(InMemoryLectioVectorStore),
            CollectionName = name,
        };
    }

    /// <inheritdoc />
    public override string Name => _name;

    /// <inheritdoc />
    public override Task<bool> CollectionExistsAsync(CancellationToken cancellationToken = default)
    {
        return _store.CollectionExistsAsync(_name, cancellationToken);
    }

    /// <inheritdoc />
    public override Task EnsureCollectionExistsAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _store.GetOrCreateCollectionState(_name, markExists: true);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public override Task EnsureCollectionDeletedAsync(CancellationToken cancellationToken = default)
    {
        return _store.EnsureCollectionDeletedAsync(_name, cancellationToken);
    }

    /// <inheritdoc />
    public override Task<TRecord?> GetAsync(
        TKey key,
        RecordRetrievalOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(key);

        if (!_store.TryGetCollectionState(_name, out InMemoryLectioVectorStore.InMemoryCollectionState? state) ||
            state is null ||
            !state.Records.TryGetValue(key, out object? rawRecord))
        {
            return Task.FromResult<TRecord?>(null);
        }

        bool includeVectors = options?.IncludeVectors ?? false;
        TRecord? typed = rawRecord as TRecord;
        return Task.FromResult(typed is null ? null : CloneRecord(typed, includeVectors));
    }

    /// <inheritdoc />
    public override async IAsyncEnumerable<TRecord> GetAsync(
        IEnumerable<TKey> keys,
        RecordRetrievalOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(keys);

        foreach (TKey key in keys)
        {
            cancellationToken.ThrowIfCancellationRequested();
            TRecord? record = await GetAsync(key, options, cancellationToken).ConfigureAwait(false);
            if (record is not null)
            {
                yield return record;
            }
        }
    }

    /// <inheritdoc />
    public override async IAsyncEnumerable<TRecord> GetAsync(
        Expression<Func<TRecord, bool>> filter,
        int top,
        FilteredRecordRetrievalOptions<TRecord>? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(top);

        if (options?.Skip is < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), options.Skip, "Skip cannot be negative.");
        }

        if (!_store.TryGetCollectionState(_name, out InMemoryLectioVectorStore.InMemoryCollectionState? state) || state is null)
        {
            yield break;
        }

        Func<TRecord, bool> predicate = filter.Compile();
        bool includeVectors = options?.IncludeVectors ?? false;
        int skip = options?.Skip ?? 0;

        IEnumerable<TRecord> query = state.Records.Values
            .OfType<TRecord>()
            .Where(predicate);

        if (options?.OrderBy is { } orderByBuilder)
        {
            FilteredRecordRetrievalOptions<TRecord>.OrderByDefinition orderByDef =
                orderByBuilder(new FilteredRecordRetrievalOptions<TRecord>.OrderByDefinition());

            if (orderByDef.Values.Count > 0)
            {
                IOrderedEnumerable<TRecord>? ordered = null;
                foreach (FilteredRecordRetrievalOptions<TRecord>.OrderByDefinition.SortInfo sort in orderByDef.Values)
                {
                    Func<TRecord, object?> selector = sort.PropertySelector.Compile();
                    if (ordered is null)
                    {
                        ordered = sort.Ascending ? query.OrderBy(selector) : query.OrderByDescending(selector);
                    }
                    else
                    {
                        ordered = sort.Ascending ? ordered.ThenBy(selector) : ordered.ThenByDescending(selector);
                    }
                }

                if (ordered is not null)
                {
                    query = ordered;
                }
            }
        }

        foreach (TRecord record in query.Skip(skip).Take(top))
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return CloneRecord(record, includeVectors);
        }

        await Task.CompletedTask.ConfigureAwait(false);
    }

    /// <inheritdoc />
    public override Task DeleteAsync(
        TKey key,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(key);

        if (_store.TryGetCollectionState(_name, out InMemoryLectioVectorStore.InMemoryCollectionState? state) && state is not null)
        {
            state.Records.TryRemove(key, out _);
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public override Task DeleteAsync(
        IEnumerable<TKey> keys,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(keys);

        if (_store.TryGetCollectionState(_name, out InMemoryLectioVectorStore.InMemoryCollectionState? state) && state is not null)
        {
            foreach (TKey key in keys)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ArgumentNullException.ThrowIfNull(key);
                state.Records.TryRemove(key, out _);
            }
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public override Task UpsertAsync(
        TRecord record,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(record);

        InMemoryLectioVectorStore.InMemoryCollectionState state = _store.GetOrCreateCollectionState(_name, markExists: true);
        UpsertSingle(state, record);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public override Task UpsertAsync(
        IEnumerable<TRecord> records,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(records);

        InMemoryLectioVectorStore.InMemoryCollectionState state = _store.GetOrCreateCollectionState(_name, markExists: true);
        foreach (TRecord record in records)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ArgumentNullException.ThrowIfNull(record);
            UpsertSingle(state, record);
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public override async IAsyncEnumerable<VectorSearchResult<TRecord>> SearchAsync<TInput>(
        TInput searchValue,
        int top,
        VectorSearchOptions<TRecord>? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(searchValue);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(top);

        if (options?.Skip is < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), options.Skip, "Skip cannot be negative.");
        }

        if (!_store.TryGetCollectionState(_name, out InMemoryLectioVectorStore.InMemoryCollectionState? state) ||
            state is null ||
            state.Records.IsEmpty)
        {
            yield break;
        }

        ReadOnlyMemory<float> queryVector = ExtractQueryVector(searchValue);
        if (queryVector.IsEmpty)
        {
            yield break;
        }

        string? vectorPropertyName = ResolveVectorPropertyName(options?.VectorProperty);
        string distanceFunction = _schema.GetDistanceFunction(vectorPropertyName);
        bool higherIsBetter = IsSimilarityMetric(distanceFunction);

        Func<TRecord, bool>? predicate = options?.Filter?.Compile();
        bool includeVectors = options?.IncludeVectors ?? false;
        double? scoreThreshold = options?.ScoreThreshold;
        int skip = options?.Skip ?? 0;

        List<(TRecord Record, double Score)> scored = [];
        foreach (object rawRecord in state.Records.Values)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (rawRecord is not TRecord record)
            {
                continue;
            }

            if (predicate is not null && !predicate(record))
            {
                continue;
            }

            ReadOnlyMemory<float> candidateVector = _schema.GetVector(record, vectorPropertyName);
            if (candidateVector.IsEmpty)
            {
                continue;
            }

            if (candidateVector.Length != queryVector.Length)
            {
                throw new InvalidOperationException(
                    $"Vector dimension mismatch in collection '{_name}': query has {queryVector.Length} dimensions, record has {candidateVector.Length}.");
            }

            double score = ComputeScore(queryVector.Span, candidateVector.Span, distanceFunction);
            if (scoreThreshold.HasValue)
            {
                bool passes = higherIsBetter
                    ? score >= scoreThreshold.Value
                    : score <= scoreThreshold.Value;

                if (!passes)
                {
                    continue;
                }
            }

            scored.Add((record, score));
        }

        IEnumerable<(TRecord Record, double Score)> ordered = higherIsBetter
            ? scored.OrderByDescending(static x => x.Score)
            : scored.OrderBy(static x => x.Score);

        foreach ((TRecord record, double score) in ordered.Skip(skip).Take(top))
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return new VectorSearchResult<TRecord>(CloneRecord(record, includeVectors), score);
        }

        await Task.CompletedTask.ConfigureAwait(false);
    }

    /// <inheritdoc />
    public override object? GetService(Type serviceType, object? serviceKey = null)
    {
        ArgumentNullException.ThrowIfNull(serviceType);

        if (serviceKey is not null)
        {
            return null;
        }

        if (serviceType == typeof(VectorStoreCollectionMetadata))
        {
            return _metadata;
        }

        if (serviceType == typeof(VectorStoreCollectionDefinition))
        {
            return _definition;
        }

        return serviceType.IsInstanceOfType(this) ? this : null;
    }

    private void UpsertSingle(InMemoryLectioVectorStore.InMemoryCollectionState state, TRecord record)
    {
        TKey key = _schema.GetKey<TKey>(record);
        ArgumentNullException.ThrowIfNull(key);

        if (_schema.DefaultVectorDimensions is { } expectedDims)
        {
            ReadOnlyMemory<float> vec = _schema.GetVector(record, vectorPropertyName: null);
            if (!vec.IsEmpty && vec.Length != expectedDims)
            {
                throw new InvalidOperationException(
                    $"Vector dimension mismatch for record key '{key}' in collection '{_name}': expected {expectedDims}, got {vec.Length}.");
            }
        }

        state.Records[key] = CloneRecord(record, includeVectors: true);
    }

    private TRecord CloneRecord(TRecord record, bool includeVectors)
    {
        if (record is LectioVectorRecord lvr)
        {
            LectioVectorRecord clone = new()
            {
                Id = lvr.Id,
                DocumentId = lvr.DocumentId,
                KnowledgeBaseId = lvr.KnowledgeBaseId,
                FileName = lvr.FileName,
                DocumentKind = lvr.DocumentKind,
                ChunkIndex = lvr.ChunkIndex,
                PageNumber = lvr.PageNumber,
                SlideNumber = lvr.SlideNumber,
                SheetName = lvr.SheetName,
                Content = lvr.Content,
                ContextHeader = lvr.ContextHeader,
                HeadingPath = lvr.HeadingPath is { Length: > 0 } ? [.. lvr.HeadingPath] : [],
                RowStart = lvr.RowStart,
                RowEnd = lvr.RowEnd,
                EstimatedTokens = lvr.EstimatedTokens,
                MetadataJson = lvr.MetadataJson,
                SectionIndex = lvr.SectionIndex,
                Vector = includeVectors ? lvr.Vector.ToArray() : default,
            };

            return (TRecord)(object)clone;
        }

        if (record is Dictionary<string, object?> dict)
        {
            Dictionary<string, object?> clone = new(dict, StringComparer.Ordinal);
            if (!includeVectors && _schema.DefaultVectorPropertyName is { } vecName)
            {
                clone.Remove(vecName);
            }

            return (TRecord)(object)clone;
        }

        return record;
    }

    private string? ResolveVectorPropertyName(Expression<Func<TRecord, object?>>? vectorPropertyExpression)
    {
        if (vectorPropertyExpression is null)
        {
            return _schema.DefaultVectorPropertyName;
        }

        Expression body = vectorPropertyExpression.Body;
        if (body is UnaryExpression unary && unary.NodeType == ExpressionType.Convert)
        {
            body = unary.Operand;
        }

        if (body is MemberExpression member)
        {
            return member.Member.Name;
        }

        return _schema.DefaultVectorPropertyName;
    }

    private static ReadOnlyMemory<float> ExtractQueryVector<TInput>(TInput searchValue)
    {
        return searchValue switch
        {
            ReadOnlyMemory<float> rom => rom,
            float[] array => array,
            Embedding<float> embedding => embedding.Vector,
            IEnumerable<float> sequence => sequence.ToArray(),
            _ => throw new NotSupportedException(
                $"Search input type '{typeof(TInput).FullName}' is not supported by {nameof(InMemoryLectioVectorStore)}. Provide ReadOnlyMemory<float>, float[], or Embedding<float>."),
        };
    }

    private static bool IsSimilarityMetric(string distanceFunction)
    {
        return !string.Equals(distanceFunction, DistanceFunction.CosineDistance, StringComparison.OrdinalIgnoreCase) &&
               !string.Equals(distanceFunction, DistanceFunction.NegativeDotProductSimilarity, StringComparison.OrdinalIgnoreCase) &&
               !string.Equals(distanceFunction, DistanceFunction.EuclideanDistance, StringComparison.OrdinalIgnoreCase) &&
               !string.Equals(distanceFunction, DistanceFunction.EuclideanSquaredDistance, StringComparison.OrdinalIgnoreCase) &&
               !string.Equals(distanceFunction, DistanceFunction.ManhattanDistance, StringComparison.OrdinalIgnoreCase);
    }

    private static double ComputeScore(
        ReadOnlySpan<float> left,
        ReadOnlySpan<float> right,
        string distanceFunction)
    {
        if (string.Equals(distanceFunction, DistanceFunction.CosineSimilarity, StringComparison.OrdinalIgnoreCase))
        {
            return CosineSimilarity(left, right);
        }

        if (string.Equals(distanceFunction, DistanceFunction.CosineDistance, StringComparison.OrdinalIgnoreCase))
        {
            return 1.0 - CosineSimilarity(left, right);
        }

        if (string.Equals(distanceFunction, DistanceFunction.DotProductSimilarity, StringComparison.OrdinalIgnoreCase))
        {
            return DotProduct(left, right);
        }

        if (string.Equals(distanceFunction, DistanceFunction.NegativeDotProductSimilarity, StringComparison.OrdinalIgnoreCase))
        {
            return -DotProduct(left, right);
        }

        if (string.Equals(distanceFunction, DistanceFunction.EuclideanDistance, StringComparison.OrdinalIgnoreCase))
        {
            return Math.Sqrt(EuclideanSquared(left, right));
        }

        if (string.Equals(distanceFunction, DistanceFunction.EuclideanSquaredDistance, StringComparison.OrdinalIgnoreCase))
        {
            return EuclideanSquared(left, right);
        }

        if (string.Equals(distanceFunction, DistanceFunction.ManhattanDistance, StringComparison.OrdinalIgnoreCase))
        {
            return ManhattanDistance(left, right);
        }

        throw new NotSupportedException($"Distance function '{distanceFunction}' is not supported by {nameof(InMemoryLectioVectorStore)}.");
    }

    private static double CosineSimilarity(ReadOnlySpan<float> left, ReadOnlySpan<float> right)
    {
        double dot = 0;
        double leftNormSq = 0;
        double rightNormSq = 0;

        for (int i = 0; i < left.Length; i++)
        {
            double l = left[i];
            double r = right[i];
            dot += l * r;
            leftNormSq += l * l;
            rightNormSq += r * r;
        }

        if (leftNormSq <= 0 || rightNormSq <= 0)
        {
            return 0;
        }

        return dot / (Math.Sqrt(leftNormSq) * Math.Sqrt(rightNormSq));
    }

    private static double DotProduct(ReadOnlySpan<float> left, ReadOnlySpan<float> right)
    {
        double dot = 0;
        for (int i = 0; i < left.Length; i++)
        {
            dot += (double)left[i] * right[i];
        }

        return dot;
    }

    private static double EuclideanSquared(ReadOnlySpan<float> left, ReadOnlySpan<float> right)
    {
        double sum = 0;
        for (int i = 0; i < left.Length; i++)
        {
            double diff = (double)left[i] - right[i];
            sum += diff * diff;
        }

        return sum;
    }

    private static double ManhattanDistance(ReadOnlySpan<float> left, ReadOnlySpan<float> right)
    {
        double sum = 0;
        for (int i = 0; i < left.Length; i++)
        {
            sum += Math.Abs((double)left[i] - right[i]);
        }

        return sum;
    }

    private sealed class RecordSchema
    {
        private readonly string _keyPropertyName;
        private readonly PropertyInfo? _keyProperty;
        private readonly Dictionary<string, VectorPropertyInfo> _vectorProperties;

        private RecordSchema(
            string keyPropertyName,
            PropertyInfo? keyProperty,
            string? defaultVectorPropertyName,
            int? defaultVectorDimensions,
            Dictionary<string, VectorPropertyInfo> vectorProperties)
        {
            _keyPropertyName = keyPropertyName;
            _keyProperty = keyProperty;
            DefaultVectorPropertyName = defaultVectorPropertyName;
            DefaultVectorDimensions = defaultVectorDimensions;
            _vectorProperties = vectorProperties;
        }

        public string? DefaultVectorPropertyName { get; }

        public int? DefaultVectorDimensions { get; }

        public static RecordSchema Resolve<T>(VectorStoreCollectionDefinition? definition)
        {
            Type type = typeof(T);
            bool isDictionary = typeof(IDictionary<string, object?>).IsAssignableFrom(type);

            string? keyName = definition?.Properties.OfType<VectorStoreKeyProperty>().FirstOrDefault()?.Name;
            PropertyInfo? keyProp = null;

            if (!isDictionary)
            {
                if (keyName is not null)
                {
                    keyProp = type.GetProperty(keyName, BindingFlags.Public | BindingFlags.Instance);
                }

                keyProp ??= type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                    .FirstOrDefault(static p => p.GetCustomAttribute<VectorStoreKeyAttribute>() is not null)
                    ?? type.GetProperty("Id", BindingFlags.Public | BindingFlags.Instance);

                keyName ??= keyProp?.Name ?? "Id";
            }
            else
            {
                keyName ??= "Id";
            }

            Dictionary<string, VectorPropertyInfo> vectors = new(StringComparer.Ordinal);
            if (definition is not null)
            {
                foreach (VectorStoreVectorProperty vp in definition.Properties.OfType<VectorStoreVectorProperty>())
                {
                    PropertyInfo? prop = isDictionary ? null : type.GetProperty(vp.Name, BindingFlags.Public | BindingFlags.Instance);
                    vectors[vp.Name] = new VectorPropertyInfo(
                        vp.Name,
                        prop,
                        vp.DistanceFunction ?? DistanceFunction.CosineSimilarity,
                        vp.Dimensions);
                }
            }

            if (vectors.Count == 0 && !isDictionary)
            {
                foreach (PropertyInfo prop in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
                {
                    VectorStoreVectorAttribute? attr = prop.GetCustomAttribute<VectorStoreVectorAttribute>();
                    if (attr is not null)
                    {
                        vectors[prop.Name] = new VectorPropertyInfo(
                            prop.Name,
                            prop,
                            attr.DistanceFunction ?? DistanceFunction.CosineSimilarity,
                            attr.Dimensions);
                    }
                }

                if (vectors.Count == 0 && type.GetProperty("Vector", BindingFlags.Public | BindingFlags.Instance) is { } fallbackVecProp)
                {
                    vectors[fallbackVecProp.Name] = new VectorPropertyInfo(
                        fallbackVecProp.Name,
                        fallbackVecProp,
                        DistanceFunction.CosineSimilarity,
                        null);
                }
            }

            VectorPropertyInfo? primaryVector = vectors.Count == 1 ? vectors.Values.First() : vectors.Values.FirstOrDefault();

            return new RecordSchema(
                keyName,
                keyProp,
                primaryVector?.Name,
                primaryVector?.Dimensions,
                vectors);
        }

        public TKeyValue GetKey<TKeyValue>(TRecord record)
        {
            if (record is LectioVectorRecord lvr && lvr.Id is TKeyValue typedId)
            {
                return typedId;
            }

            if (record is IDictionary<string, object?> dict && dict.TryGetValue(_keyPropertyName, out object? dictVal) && dictVal is TKeyValue typedDictKey)
            {
                return typedDictKey;
            }

            if (_keyProperty is not null && _keyProperty.GetValue(record) is TKeyValue propVal)
            {
                return propVal;
            }

            throw new InvalidOperationException(
                $"Unable to extract key property '{_keyPropertyName}' of type '{typeof(TKeyValue).Name}' from record type '{typeof(TRecord).Name}'.");
        }

        public string GetDistanceFunction(string? vectorPropertyName)
        {
            string? target = vectorPropertyName ?? DefaultVectorPropertyName;
            if (target is not null && _vectorProperties.TryGetValue(target, out VectorPropertyInfo? info))
            {
                return info.DistanceFunction;
            }

            return DistanceFunction.CosineSimilarity;
        }

        public ReadOnlyMemory<float> GetVector(TRecord record, string? vectorPropertyName)
        {
            string? target = vectorPropertyName ?? DefaultVectorPropertyName;
            if (record is LectioVectorRecord lvr && (target is null || string.Equals(target, nameof(LectioVectorRecord.Vector), StringComparison.Ordinal)))
            {
                return lvr.Vector;
            }

            if (target is not null && record is IDictionary<string, object?> dict && dict.TryGetValue(target, out object? rawDictVec))
            {
                return ConvertVectorValue(rawDictVec);
            }

            if (target is not null &&
                _vectorProperties.TryGetValue(target, out VectorPropertyInfo? info) &&
                info.Property is not null)
            {
                return ConvertVectorValue(info.Property.GetValue(record));
            }

            return ReadOnlyMemory<float>.Empty;
        }

        private static ReadOnlyMemory<float> ConvertVectorValue(object? raw)
        {
            return raw switch
            {
                null => ReadOnlyMemory<float>.Empty,
                ReadOnlyMemory<float> rom => rom,
                float[] array => array,
                Embedding<float> emb => emb.Vector,
                _ => throw new NotSupportedException($"Vector value type '{raw.GetType().FullName}' is not supported."),
            };
        }

        private sealed record VectorPropertyInfo(
            string Name,
            PropertyInfo? Property,
            string DistanceFunction,
            int? Dimensions);
    }
}
