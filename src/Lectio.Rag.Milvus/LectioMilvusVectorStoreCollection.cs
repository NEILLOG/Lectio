using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;

using Lectio.Abstractions;
using Lectio.Rag.Abstractions;

using Microsoft.Extensions.AI;
using Microsoft.Extensions.VectorData;

using Milvus.Client;

namespace Lectio.Rag;

internal sealed class LectioMilvusVectorStoreCollection : VectorStoreCollection<string, LectioVectorRecord>
{
    // The Milvus proxy accepts 64 MB per request by default; half of it leaves room for encoding overhead.
    private const long MaxUpsertBytes = 32L * 1024 * 1024;

    // Milvus rejects an empty query expression without a primary key condition; keys are never empty.
    private const string MatchAllExpression = MilvusRecordMapper.KeyField + " != \"\"";

    private static readonly TimeSpan LoadPollInterval = TimeSpan.FromMilliseconds(200);

    private readonly MilvusConnection _connection;
    private readonly MilvusVectorStoreOptions _options;
    private readonly VectorStoreCollectionDefinition? _definition;
    private readonly VectorStoreCollectionMetadata _metadata;
    private readonly VectorSettings _settings;
    private readonly int? _dimensions;

    public LectioMilvusVectorStoreCollection(MilvusConnection connection, string name, VectorStoreCollectionDefinition? definition)
    {
        _connection = connection;
        _options = connection.Options;
        _definition = definition;
        Name = name;

        VectorStoreVectorProperty? vector = ValidateDefinition(definition);
        _dimensions = vector?.Dimensions;
        _settings = VectorSettings.Resolve(
            vector?.DistanceFunction ?? _options.DistanceFunction,
            vector?.IndexKind ?? _options.IndexKind);
        _metadata = new VectorStoreCollectionMetadata
        {
            VectorStoreSystemName = LectioMilvusVectorStore.SystemName,
            VectorStoreName = _options.Database,
            CollectionName = name,
        };
    }

    public override string Name { get; }

    public override Task<bool> CollectionExistsAsync(CancellationToken cancellationToken = default) =>
        LectioMilvusVectorStore.ExistsAsync(_connection, Name, LectioStage.Indexing, cancellationToken);

    public override Task EnsureCollectionDeletedAsync(CancellationToken cancellationToken = default) =>
        LectioMilvusVectorStore.EnsureDeletedAsync(_connection, Name, cancellationToken);

    /// <summary>
    /// Creates, indexes, and loads the collection. Each step is checked separately so a collection left half-created
    /// by an interrupted earlier call is completed instead of staying unsearchable.
    /// </summary>
    public override async Task EnsureCollectionExistsAsync(CancellationToken cancellationToken = default)
    {
        if (await CollectionExistsAsync(cancellationToken).ConfigureAwait(false))
        {
            CollectionSchema schema = await _connection.RunAsync(
                LectioStage.Indexing, "describe collection", (g, ct) => g.DescribeCollectionAsync(Name, ct), cancellationToken).ConfigureAwait(false);

            if (MilvusRecordMapper.FindIncompatibility(schema, _dimensions) is { } reason)
            {
                throw Incompatible(reason);
            }

            _connection.SetOptionalFields(Name, MilvusRecordMapper.HasOptionalFields(schema));
        }
        else
        {
            int dimensions = _dimensions ?? throw new InvalidOperationException(
                "A collection definition with vector dimensions is required to create a Milvus collection.");
            await _connection.RunAsync(
                LectioStage.Indexing,
                "create collection",
                (g, ct) => g.CreateCollectionAsync(Name, MilvusRecordMapper.CreateSchema(dimensions, _options), ct),
                cancellationToken).ConfigureAwait(false);
            _connection.SetOptionalFields(Name, true);
        }

        await EnsureIndexAsync(cancellationToken).ConfigureAwait(false);
        await EnsureLoadedAsync(LectioStage.Indexing, cancellationToken).ConfigureAwait(false);
    }

    public override async Task<LectioVectorRecord?> GetAsync(
        string key, RecordRetrievalOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(key);

        LectioVectorRecord[] records = await QueryAsync(
            MilvusFilterTranslator.KeyIn([key]), limit: 1, skip: 0, options?.IncludeVectors ?? false, cancellationToken).ConfigureAwait(false);
        return records.FirstOrDefault();
    }

    public override IAsyncEnumerable<LectioVectorRecord> GetAsync(
        IEnumerable<string> keys, RecordRetrievalOptions? options = null, CancellationToken cancellationToken = default)
    {
        string[] distinct = DistinctKeys(keys);
        return Iterate(cancellationToken);

        async IAsyncEnumerable<LectioVectorRecord> Iterate([EnumeratorCancellation] CancellationToken token)
        {
            foreach (string[] batch in distinct.Chunk(_options.BatchSize))
            {
                LectioVectorRecord[] records = await QueryAsync(
                    MilvusFilterTranslator.KeyIn(batch), batch.Length, skip: 0, options?.IncludeVectors ?? false, token).ConfigureAwait(false);

                // Milvus returns rows in its own order; callers expect the order of the requested keys.
                Dictionary<string, LectioVectorRecord> byKey = new(StringComparer.Ordinal);
                foreach (LectioVectorRecord record in records)
                {
                    byKey[record.Id] = record;
                }

                foreach (string key in batch)
                {
                    if (byKey.TryGetValue(key, out LectioVectorRecord? found))
                    {
                        yield return found;
                    }
                }
            }
        }
    }

    public override IAsyncEnumerable<LectioVectorRecord> GetAsync(
        Expression<Func<LectioVectorRecord, bool>> filter,
        int top,
        FilteredRecordRetrievalOptions<LectioVectorRecord>? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        int skip = options?.Skip ?? 0;
        ValidateWindow(top, skip);

        if (options?.OrderBy is not null)
        {
            throw new NotSupportedException("OrderBy is not supported by the Milvus vector store.");
        }

        MilvusFilter translated = MilvusFilterTranslator.Translate(filter);
        return Iterate(cancellationToken);

        async IAsyncEnumerable<LectioVectorRecord> Iterate([EnumeratorCancellation] CancellationToken token)
        {
            if (translated.MatchesNothing)
            {
                yield break;
            }

            LectioVectorRecord[] records = await QueryAsync(
                translated.Expression ?? MatchAllExpression, top, skip, options?.IncludeVectors ?? false, token).ConfigureAwait(false);
            foreach (LectioVectorRecord record in records)
            {
                yield return record;
            }
        }
    }

    public override Task UpsertAsync(LectioVectorRecord record, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        return UpsertAsync([record], cancellationToken);
    }

    public override async Task UpsertAsync(IEnumerable<LectioVectorRecord> records, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(records);

        // Everything is validated before the first write so bad input does not leave a partial upsert behind.
        List<(LectioVectorRecord Record, long Size)> validated = records
            .Select(r => (r, MilvusRecordMapper.Validate(r, _dimensions, _options)))
            .ToList();

        // Milvus stores both rows when one request repeats a primary key; keep the last one, as sequential upserts would.
        Dictionary<string, int> lastIndex = new(StringComparer.Ordinal);
        for (int i = 0; i < validated.Count; i++)
        {
            lastIndex[validated[i].Record.Id] = i;
        }

        List<LectioVectorRecord> batch = [];
        long batchSize = 0;
        bool? includeOptional = null;
        for (int i = 0; i < validated.Count; i++)
        {
            (LectioVectorRecord record, long size) = validated[i];
            if (lastIndex[record.Id] != i)
            {
                continue;
            }

            if (batch.Count > 0 && (batch.Count == _options.BatchSize || batchSize + size > MaxUpsertBytes))
            {
                await FlushAsync().ConfigureAwait(false);
            }

            batch.Add(record);
            batchSize += size;
        }

        if (batch.Count > 0)
        {
            await FlushAsync().ConfigureAwait(false);
        }

        async Task FlushAsync()
        {
            includeOptional ??= await HasOptionalFieldsAsync(LectioStage.Indexing, cancellationToken).ConfigureAwait(false);
            IReadOnlyList<FieldData> fields = MilvusRecordMapper.ToFieldData(batch, includeOptional.Value);
            await _connection.RunAsync(
                LectioStage.Indexing, "upsert", (g, ct) => g.UpsertAsync(Name, fields, ct), cancellationToken).ConfigureAwait(false);
            batch.Clear();
            batchSize = 0;
        }
    }

    public override Task DeleteAsync(string key, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(key);
        return DeleteAsync([key], cancellationToken);
    }

    public override async Task DeleteAsync(IEnumerable<string> keys, CancellationToken cancellationToken = default)
    {
        foreach (string[] batch in DistinctKeys(keys).Chunk(_options.BatchSize))
        {
            string expression = MilvusFilterTranslator.KeyIn(batch);
            try
            {
                await _connection.RunAsync(
                    LectioStage.Deleting, "delete", (g, ct) => g.DeleteAsync(Name, expression, ct), cancellationToken).ConfigureAwait(false);
            }
            catch (LectioException ex) when (MilvusConnection.IsMilvusCode(ex.InnerException, (int)MilvusErrorCode.CollectionNotFound))
            {
                // The records are already gone with their collection.
                return;
            }
        }
    }

    public override IAsyncEnumerable<VectorSearchResult<LectioVectorRecord>> SearchAsync<TInput>(
        TInput searchValue,
        int top,
        VectorSearchOptions<LectioVectorRecord>? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(searchValue);
        int skip = options?.Skip ?? 0;
        ValidateWindow(top, skip);
        ValidateSearchOptions(options);

        ReadOnlyMemory<float> vector = ExtractVector(searchValue);
        if (vector.IsEmpty || (_dimensions is { } expected && vector.Length != expected))
        {
            throw new LectioException(
                LectioErrorCodes.VectorStoreFailed,
                $"Query vector dimension mismatch: expected {_dimensions?.ToString(CultureInfo.InvariantCulture) ?? "a non-empty vector"}, got {vector.Length}.",
                stage: LectioStage.Searching);
        }

        MilvusFilter filter = options?.Filter is { } expression
            ? MilvusFilterTranslator.Translate(expression)
            : MilvusFilter.MatchAll;
        return Iterate(cancellationToken);

        async IAsyncEnumerable<VectorSearchResult<LectioVectorRecord>> Iterate([EnumeratorCancellation] CancellationToken token)
        {
            if (filter.MatchesNothing)
            {
                yield break;
            }

            bool includeVectors = options?.IncludeVectors ?? false;
            bool includeOptional = await HasOptionalFieldsAsync(LectioStage.Searching, token).ConfigureAwait(false);
            SearchParameters parameters = CreateSearchParameters(filter.Expression, top, skip, includeVectors, includeOptional);
            MilvusSearchPage page = await RunLoadedAsync(
                LectioStage.Searching,
                "search",
                (g, ct) => g.SearchAsync(Name, MilvusRecordMapper.VectorField, vector, _settings.Metric, top, parameters, ct),
                token).ConfigureAwait(false);

            LectioVectorRecord[] records = MilvusRecordMapper.ToRecords(page.Fields, includeVectors, LectioStage.Searching);
            if (records.Length != page.Scores.Count)
            {
                throw new LectioException(
                    LectioErrorCodes.VectorStoreFailed,
                    "Milvus returned a different number of records and scores.",
                    stage: LectioStage.Searching);
            }

            for (int i = 0; i < records.Length; i++)
            {
                double score = _settings.ToScore(page.Scores[i]);

                // Results are ordered best first, so filtering here equals a server-side range search of the same window.
                if (options?.ScoreThreshold is { } threshold && !_settings.PassesThreshold(score, threshold))
                {
                    yield break;
                }

                yield return new VectorSearchResult<LectioVectorRecord>(records[i], score);
            }
        }
    }

    public override object? GetService(Type serviceType, object? serviceKey = null)
    {
        ArgumentNullException.ThrowIfNull(serviceType);

        return serviceKey is not null ? null
            : serviceType == typeof(VectorStoreCollectionMetadata) ? _metadata
            : serviceType == typeof(VectorStoreCollectionDefinition) ? _definition
            : serviceType.IsInstanceOfType(this) ? this
            : null;
    }

    private static VectorStoreVectorProperty? ValidateDefinition(VectorStoreCollectionDefinition? definition)
    {
        VectorStoreVectorProperty? vector = null;
        foreach (VectorStoreProperty property in definition?.Properties ?? [])
        {
            if (!MilvusRecordMapper.Fields.ContainsKey(property.Name)
                || (property.StorageName is not null && property.StorageName != property.Name))
            {
                throw new NotSupportedException(
                    $"Property '{property.Name}' is not a {nameof(LectioVectorRecord)} property stored under its own name.");
            }

            vector = property as VectorStoreVectorProperty ?? vector;
        }

        return vector;
    }

    private static string[] DistinctKeys(IEnumerable<string> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        string[] distinct = keys.Distinct(StringComparer.Ordinal).ToArray();
        return distinct.Contains(null!) ? throw new ArgumentException("Keys cannot contain null.", nameof(keys)) : distinct;
    }

    private static void ValidateWindow(int top, int skip)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(top, 1);

        if ((long)top + skip > MilvusVectorStoreOptions.MaxResultWindow)
        {
            throw new ArgumentOutOfRangeException(
                nameof(top), top, $"Milvus limits top + skip to {MilvusVectorStoreOptions.MaxResultWindow}.");
        }
    }

    // Rejected rather than silently ignored. Looked up by name because newer VectorData.Abstractions versions, which the
    // host application may bring in, removed the property: a compiled reference would fail every search there.
    private static readonly PropertyInfo? ObsoleteFilter = typeof(VectorSearchOptions<LectioVectorRecord>).GetProperty("OldFilter");

    private static void ValidateSearchOptions(VectorSearchOptions<LectioVectorRecord>? options)
    {
        if (options is not null && ObsoleteFilter?.GetValue(options) is not null)
        {
            throw new NotSupportedException("The obsolete VectorSearchFilter is not supported; use Filter instead.");
        }

        if (options?.VectorProperty is { } selector)
        {
            Expression body = selector.Body is UnaryExpression { NodeType: ExpressionType.Convert } convert ? convert.Operand : selector.Body;
            if (body is not MemberExpression { Member.Name: MilvusRecordMapper.VectorField })
            {
                throw new NotSupportedException($"Only the '{MilvusRecordMapper.VectorField}' property can be searched.");
            }
        }
    }

    private static ReadOnlyMemory<float> ExtractVector<TInput>(TInput searchValue) => searchValue switch
    {
        ReadOnlyMemory<float> memory => memory,
        float[] array => array,
        Embedding<float> embedding => embedding.Vector,
        _ => throw new NotSupportedException(
            $"Search input type '{typeof(TInput).Name}' is not supported. Provide ReadOnlyMemory<float>, float[], or Embedding<float>."),
    };

    private SearchParameters CreateSearchParameters(string? expression, int top, int skip, bool includeVectors, bool includeOptional)
    {
        SearchParameters parameters = new()
        {
            Expression = expression,
            ConsistencyLevel = _options.SearchConsistencyLevel,
        };

        if (skip > 0)
        {
            parameters.Offset = skip;
        }

        if (_settings.Index == IndexType.Hnsw)
        {
            // Milvus searches top + offset candidates and rejects an ef below that.
            parameters.ExtraParameters["ef"] =
                Math.Max(_options.HnswEfSearch, top + skip).ToString(CultureInfo.InvariantCulture);
        }

        foreach (string field in MilvusRecordMapper.OutputFields(includeVectors, includeOptional))
        {
            parameters.OutputFields.Add(field);
        }

        return parameters;
    }

    private async Task<LectioVectorRecord[]> QueryAsync(
        string expression, int limit, int skip, bool includeVectors, CancellationToken cancellationToken)
    {
        QueryParameters parameters = new() { Limit = limit, ConsistencyLevel = ConsistencyLevel.Strong };
        if (skip > 0)
        {
            parameters.Offset = skip;
        }

        bool includeOptional = await HasOptionalFieldsAsync(LectioStage.Indexing, cancellationToken).ConfigureAwait(false);
        foreach (string field in MilvusRecordMapper.OutputFields(includeVectors, includeOptional))
        {
            parameters.OutputFields.Add(field);
        }

        IReadOnlyList<FieldData> fields = await RunLoadedAsync(
            LectioStage.Indexing, "query", (g, ct) => g.QueryAsync(Name, expression, parameters, ct), cancellationToken).ConfigureAwait(false);
        return MilvusRecordMapper.ToRecords(fields, includeVectors, LectioStage.Indexing);
    }

    /// <summary>
    /// Whether the collection has the fields added after 0.2.0. Unknown collections (for example ones that do not exist)
    /// are treated as current and not cached, so the actual operation reports the same error as before.
    /// </summary>
    private async Task<bool> HasOptionalFieldsAsync(LectioStage stage, CancellationToken cancellationToken)
    {
        if (_connection.GetOptionalFields(Name) is { } known)
        {
            return known;
        }

        CollectionSchema? schema = await _connection.RunAsync(
            stage,
            "describe collection",
            async (g, ct) =>
            {
                try
                {
                    return await g.DescribeCollectionAsync(Name, ct).ConfigureAwait(false);
                }
                catch (MilvusException ex) when (ex.ErrorCode == MilvusErrorCode.CollectionNotFound)
                {
                    return null;
                }
            },
            cancellationToken).ConfigureAwait(false);

        if (schema is null)
        {
            return true;
        }

        bool present = MilvusRecordMapper.HasOptionalFields(schema);
        _connection.SetOptionalFields(Name, present);
        return present;
    }

    /// <summary>Reads need a loaded collection; one that was released or never finished loading is loaded on demand.</summary>
    private async Task<T> RunLoadedAsync<T>(
        LectioStage stage, string operation, Func<IMilvusGateway, CancellationToken, Task<T>> call, CancellationToken cancellationToken)
    {
        try
        {
            return await _connection.RunAsync(stage, operation, call, cancellationToken).ConfigureAwait(false);
        }
        catch (LectioException ex) when (MilvusConnection.IsMilvusCode(ex.InnerException, MilvusConnection.CollectionNotLoadedCode))
        {
            await EnsureLoadedAsync(stage, cancellationToken).ConfigureAwait(false);
            return await _connection.RunAsync(stage, operation, call, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task EnsureIndexAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<IReadOnlyDictionary<string, string>> indexes = await _connection.RunAsync(
            LectioStage.Indexing,
            "describe index",
            async (g, ct) =>
            {
                try
                {
                    return await g.DescribeIndexesAsync(Name, MilvusRecordMapper.VectorField, ct).ConfigureAwait(false);
                }
                catch (MilvusException ex) when (ex.ErrorCode == MilvusErrorCode.IndexNotFound)
                {
                    return [];
                }
            },
            cancellationToken).ConfigureAwait(false);

        if (indexes.Count > 0)
        {
            string expected = _settings.Metric.ToString();
            if (indexes[0].TryGetValue("metric_type", out string? actual)
                && !string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
            {
                throw Incompatible($"vector index metric is {actual}, expected {expected.ToUpperInvariant()}");
            }

            return;
        }

        Dictionary<string, string> parameters = _settings.Index == IndexType.Hnsw
            ? new()
            {
                ["M"] = _options.HnswM.ToString(CultureInfo.InvariantCulture),
                ["efConstruction"] = _options.HnswEfConstruction.ToString(CultureInfo.InvariantCulture),
            }
            : [];
        await _connection.RunAsync(
            LectioStage.Indexing,
            "create index",
            (g, ct) => g.CreateIndexAsync(Name, MilvusRecordMapper.VectorField, _settings.Index, _settings.Metric, parameters, ct),
            cancellationToken).ConfigureAwait(false);
    }

    private async Task EnsureLoadedAsync(LectioStage stage, CancellationToken cancellationToken)
    {
        // Loading an already loaded collection fails when an operator chose another replica count, so ask first.
        long progress = await _connection.RunAsync(
            stage,
            "load status",
            async (g, ct) =>
            {
                try
                {
                    return await g.GetLoadingProgressAsync(Name, ct).ConfigureAwait(false);
                }
                catch (MilvusException ex) when ((int)ex.ErrorCode == MilvusConnection.CollectionNotLoadedCode)
                {
                    return 0;
                }
            },
            cancellationToken).ConfigureAwait(false);

        if (progress <= 0)
        {
            await _connection.RunAsync(stage, "load collection", (g, ct) => g.LoadAsync(Name, ct), cancellationToken).ConfigureAwait(false);
        }

        long started = Environment.TickCount64;
        while (progress < 100)
        {
            progress = await _connection.RunAsync(
                stage, "load status", (g, ct) => g.GetLoadingProgressAsync(Name, ct), cancellationToken).ConfigureAwait(false);
            if (progress >= 100)
            {
                return;
            }

            if (Environment.TickCount64 - started > _options.LoadTimeout.TotalMilliseconds)
            {
                throw MilvusConnection.Unavailable(stage, "load collection", inner: null);
            }

            await Task.Delay(LoadPollInterval, cancellationToken).ConfigureAwait(false);
        }
    }

    private LectioException Incompatible(string reason) => new(
        LectioErrorCodes.VectorStoreFailed,
        $"Existing Milvus collection '{Name}' is incompatible: {reason}.",
        stage: LectioStage.Indexing);
}
