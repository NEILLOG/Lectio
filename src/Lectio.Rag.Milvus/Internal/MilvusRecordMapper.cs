using System.Collections.Frozen;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

using Lectio.Abstractions;
using Lectio.Rag.Abstractions;

using Milvus.Client;

namespace Lectio.Rag;

internal enum MilvusFieldKind
{
    String,
    NullableString,
    Int32,
    NullableInt32,
    Json,
    Vector,
}

/// <summary>
/// Maps <see cref="LectioVectorRecord"/> to a Milvus 2.4 compatible schema, which has no nullable fields.
/// </summary>
internal static class MilvusRecordMapper
{
    public const string KeyField = nameof(LectioVectorRecord.Id);
    public const string VectorField = nameof(LectioVectorRecord.Vector);
    public const int NullInt32 = int.MinValue;

    /// <summary>Added in 0.2.1. Collections created by 0.2.0 lack it; they stay usable and read it back as null.</summary>
    public const string SectionIndexField = nameof(LectioVectorRecord.SectionIndex);

    private const char NullEscape = '~';

    // Default escaping turns each CJK character into six bytes, which would waste the byte-limited VarChar field.
    private static readonly JsonSerializerOptions JsonOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static readonly StringColumn[] StringColumns =
    [
        new(KeyField, false, true, static r => r.Id, static (r, v) => r.Id = v!),
        new(nameof(LectioVectorRecord.DocumentId), false, true, static r => r.DocumentId, static (r, v) => r.DocumentId = v!),
        new(nameof(LectioVectorRecord.KnowledgeBaseId), false, true, static r => r.KnowledgeBaseId, static (r, v) => r.KnowledgeBaseId = v!),
        new(nameof(LectioVectorRecord.FileName), false, true, static r => r.FileName, static (r, v) => r.FileName = v!),
        new(nameof(LectioVectorRecord.DocumentKind), false, true, static r => r.DocumentKind, static (r, v) => r.DocumentKind = v!),
        new(nameof(LectioVectorRecord.SheetName), true, true, static r => r.SheetName, static (r, v) => r.SheetName = v),
        new(nameof(LectioVectorRecord.Content), false, false, static r => r.Content, static (r, v) => r.Content = v!),
        new(nameof(LectioVectorRecord.ContextHeader), true, false, static r => r.ContextHeader, static (r, v) => r.ContextHeader = v),
        new(nameof(LectioVectorRecord.HeadingPath), false, false, static r => SerializePath(r.HeadingPath), static (r, v) => r.HeadingPath = DeserializePath(v!)),
        new(nameof(LectioVectorRecord.MetadataJson), true, false, static r => r.MetadataJson, static (r, v) => r.MetadataJson = v),
    ];

    private static readonly IntColumn[] IntColumns =
    [
        new(nameof(LectioVectorRecord.ChunkIndex), false, static r => r.ChunkIndex, static (r, v) => r.ChunkIndex = v!.Value),
        new(nameof(LectioVectorRecord.PageNumber), true, static r => r.PageNumber, static (r, v) => r.PageNumber = v),
        new(nameof(LectioVectorRecord.SlideNumber), true, static r => r.SlideNumber, static (r, v) => r.SlideNumber = v),
        new(nameof(LectioVectorRecord.RowStart), true, static r => r.RowStart, static (r, v) => r.RowStart = v),
        new(nameof(LectioVectorRecord.RowEnd), true, static r => r.RowEnd, static (r, v) => r.RowEnd = v),
        new(nameof(LectioVectorRecord.EstimatedTokens), false, static r => r.EstimatedTokens, static (r, v) => r.EstimatedTokens = v!.Value),
        new(SectionIndexField, true, static r => r.SectionIndex, static (r, v) => r.SectionIndex = v, Optional: true),
    ];

    public static FrozenDictionary<string, MilvusFieldKind> Fields { get; } = BuildFieldKinds();

    /// <summary>
    /// Null is stored as the empty string. Real values made only of the escape character (including the empty
    /// string) get one extra escape character, so every other value is stored verbatim and nothing collides.
    /// </summary>
    public static string EncodeNullable(string? value) =>
        value is null ? string.Empty : IsEscapeRun(value) ? value + NullEscape : value;

    public static string? DecodeNullable(string stored) =>
        stored.Length == 0 ? null : IsEscapeRun(stored) ? stored[1..] : stored;

    public static CollectionSchema CreateSchema(int dimensions, MilvusVectorStoreOptions options)
    {
        CollectionSchema schema = new();
        foreach (StringColumn column in StringColumns)
        {
            schema.Fields.Add(FieldSchema.CreateVarchar(column.Name, column.MaxLength(options), isPrimaryKey: column.Name == KeyField));
        }

        foreach (IntColumn column in IntColumns)
        {
            schema.Fields.Add(FieldSchema.Create<int>(column.Name));
        }

        schema.Fields.Add(FieldSchema.CreateFloatVector(VectorField, dimensions));
        return schema;
    }

    /// <summary>Returns why an existing collection cannot hold Lectio records, or null when it can.</summary>
    public static string? FindIncompatibility(CollectionSchema schema, int? dimensions)
    {
        Dictionary<string, FieldSchema> existing = schema.Fields.ToDictionary(static f => f.Name, StringComparer.Ordinal);
        foreach ((string name, MilvusFieldKind kind) in Fields)
        {
            MilvusDataType expected = kind switch
            {
                MilvusFieldKind.Vector => MilvusDataType.FloatVector,
                MilvusFieldKind.Int32 or MilvusFieldKind.NullableInt32 => MilvusDataType.Int32,
                _ => MilvusDataType.VarChar,
            };

            if (!existing.TryGetValue(name, out FieldSchema? field))
            {
                if (IsOptional(name))
                {
                    continue;
                }

                return $"field '{name}' is missing";
            }

            if (field.DataType != expected || field.IsPrimaryKey != (name == KeyField))
            {
                return $"field '{name}' has an incompatible definition";
            }
        }

        int? actual = existing[VectorField].Dimension;
        return dimensions is not null && actual != dimensions
            ? $"vector dimension is {actual}, expected {dimensions}"
            : null;
    }

    /// <summary>Validates a record before anything is written and returns its approximate payload size in bytes.</summary>
    public static long Validate(LectioVectorRecord record, int? dimensions, MilvusVectorStoreOptions options)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentException.ThrowIfNullOrEmpty(record.Id, nameof(record));

        if (record.Vector.IsEmpty || (dimensions is { } expected && record.Vector.Length != expected))
        {
            throw Failed($"Vector dimension mismatch: expected {dimensions?.ToString() ?? "a non-empty vector"}, got {record.Vector.Length}.");
        }

        long size = (long)record.Vector.Length * sizeof(float);
        foreach (StringColumn column in StringColumns)
        {
            int bytes = Encoding.UTF8.GetByteCount(column.Encode(record));
            int limit = column.MaxLength(options);
            if (bytes > limit)
            {
                throw Failed($"Field '{column.Name}' is {bytes} UTF-8 bytes, which exceeds the limit of {limit}.");
            }

            size += bytes;
        }

        foreach (IntColumn column in IntColumns)
        {
            if (column.Nullable && column.Get(record) == NullInt32)
            {
                throw new ArgumentException($"Field '{column.Name}' cannot store {NullInt32}, which represents null.", nameof(record));
            }
        }

        return size;

        static LectioException Failed(string message) =>
            new(LectioErrorCodes.VectorStoreFailed, message, stage: LectioStage.Indexing);
    }

    /// <summary>Returns whether an existing collection has every optional field (currently only <see cref="SectionIndexField"/>).</summary>
    public static bool HasOptionalFields(CollectionSchema schema) =>
        schema.Fields.Any(static f => f.Name == SectionIndexField && f.DataType == MilvusDataType.Int32);

    public static IReadOnlyList<FieldData> ToFieldData(IReadOnlyList<LectioVectorRecord> records, bool includeOptional = true)
    {
        List<FieldData> fields = new(Fields.Count);
        foreach (StringColumn column in StringColumns)
        {
            fields.Add(FieldData.CreateVarChar(column.Name, records.Select(column.Encode).ToArray()));
        }

        foreach (IntColumn column in IntColumns)
        {
            if (column.Optional && !includeOptional)
            {
                continue;
            }

            fields.Add(FieldData.Create(column.Name, records.Select(r => column.Get(r) ?? NullInt32).ToArray()));
        }

        fields.Add(FieldData.CreateFloatVector(VectorField, records.Select(static r => r.Vector).ToArray()));
        return fields;
    }

    public static IEnumerable<string> OutputFields(bool includeVectors, bool includeOptional = true) =>
        Fields.Keys.Where(name => (includeVectors || name != VectorField) && (includeOptional || !IsOptional(name)));

    /// <summary>Converts column-oriented results to records. Milvus omits or empties all columns when nothing matched.</summary>
    public static LectioVectorRecord[] ToRecords(IReadOnlyList<FieldData> fields, bool includeVectors, LectioStage stage)
    {
        Dictionary<string, FieldData> byName = fields
            .Where(static f => f.FieldName is not null)
            .ToDictionary(static f => f.FieldName!, StringComparer.Ordinal);

        int count = byName.TryGetValue(KeyField, out FieldData? keys) ? checked((int)keys.RowCount) : 0;
        LectioVectorRecord[] records = new LectioVectorRecord[count];
        if (count == 0)
        {
            return records;
        }

        for (int i = 0; i < count; i++)
        {
            records[i] = new LectioVectorRecord();
        }

        foreach (StringColumn column in StringColumns)
        {
            IReadOnlyList<string?> data = Column<string?>(byName, column.Name, count, stage);
            for (int i = 0; i < count; i++)
            {
                string stored = data[i] ?? string.Empty;
                try
                {
                    column.Set(records[i], column.Nullable ? DecodeNullable(stored) : stored);
                }
                catch (JsonException ex)
                {
                    throw new LectioException(
                        LectioErrorCodes.VectorStoreFailed,
                        $"Stored field '{column.Name}' is not a JSON string array.",
                        stage: stage,
                        innerException: ex);
                }
            }
        }

        foreach (IntColumn column in IntColumns)
        {
            if (column.Optional && !byName.ContainsKey(column.Name))
            {
                continue; // collection created before the field existed: the property stays null
            }

            IReadOnlyList<int> data = Column<int>(byName, column.Name, count, stage);
            for (int i = 0; i < count; i++)
            {
                column.Set(records[i], column.Nullable && data[i] == NullInt32 ? null : data[i]);
            }
        }

        if (includeVectors)
        {
            IReadOnlyList<ReadOnlyMemory<float>> data = Column<ReadOnlyMemory<float>>(byName, VectorField, count, stage);
            for (int i = 0; i < count; i++)
            {
                records[i].Vector = data[i];
            }
        }

        return records;
    }

    private static IReadOnlyList<T> Column<T>(Dictionary<string, FieldData> fields, string name, int count, LectioStage stage) =>
        fields.TryGetValue(name, out FieldData? field) && field is FieldData<T> typed && typed.Data.Count == count
            ? typed.Data
            : throw new LectioException(
                LectioErrorCodes.VectorStoreFailed,
                $"Milvus returned a missing or malformed column for field '{name}'.",
                stage: stage);

    private static bool IsOptional(string name) => IntColumns.Any(c => c.Optional && c.Name == name);

    private static bool IsEscapeRun(string value) => value.AsSpan().TrimStart(NullEscape).IsEmpty;

    private static string SerializePath(string[]? path) => JsonSerializer.Serialize(path ?? [], JsonOptions);

    private static string[] DeserializePath(string json) =>
        json.Length == 0 ? [] : JsonSerializer.Deserialize<string[]>(json) ?? [];

    private static FrozenDictionary<string, MilvusFieldKind> BuildFieldKinds()
    {
        Dictionary<string, MilvusFieldKind> kinds = new(StringComparer.Ordinal);
        foreach (StringColumn column in StringColumns)
        {
            kinds[column.Name] = column.Name == nameof(LectioVectorRecord.HeadingPath) ? MilvusFieldKind.Json
                : column.Nullable ? MilvusFieldKind.NullableString
                : MilvusFieldKind.String;
        }

        foreach (IntColumn column in IntColumns)
        {
            kinds[column.Name] = column.Nullable ? MilvusFieldKind.NullableInt32 : MilvusFieldKind.Int32;
        }

        kinds[VectorField] = MilvusFieldKind.Vector;
        return kinds.ToFrozenDictionary(StringComparer.Ordinal);
    }

    private sealed record StringColumn(
        string Name,
        bool Nullable,
        bool IsIdentifier,
        Func<LectioVectorRecord, string?> Get,
        Action<LectioVectorRecord, string?> Set)
    {
        public string Encode(LectioVectorRecord record) =>
            Nullable ? EncodeNullable(Get(record)) : Get(record) ?? string.Empty;

        public int MaxLength(MilvusVectorStoreOptions options) =>
            IsIdentifier ? options.MaxIdentifierLength : options.MaxTextLength;
    }

    private sealed record IntColumn(
        string Name,
        bool Nullable,
        Func<LectioVectorRecord, int?> Get,
        Action<LectioVectorRecord, int?> Set,
        bool Optional = false);
}
