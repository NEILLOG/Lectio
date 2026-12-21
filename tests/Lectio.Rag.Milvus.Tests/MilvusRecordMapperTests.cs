using Lectio.Abstractions;
using Lectio.Rag;
using Lectio.Rag.Abstractions;

using Milvus.Client;

namespace Lectio.Rag.Milvus.Tests;

public sealed class MilvusRecordMapperTests
{
    private static readonly MilvusVectorStoreOptions Options = new() { Host = "localhost" };

    internal static LectioVectorRecord Full(string id = "doc:0") => new()
    {
        Id = id,
        DocumentId = "doc",
        KnowledgeBaseId = "kb",
        FileName = "檔案.xlsx",
        DocumentKind = "Excel",
        ChunkIndex = 4,
        PageNumber = 1,
        SlideNumber = 2,
        SheetName = "Sheet1",
        Content = "content \"quoted\" \\ 中文 \U0001F600",
        ContextHeader = "header",
        HeadingPath = ["第一章", "a\"b"],
        RowStart = 10,
        RowEnd = 20,
        EstimatedTokens = 99,
        MetadataJson = "{\"k\":\"v\"}",
        SectionIndex = 7,
        Vector = new float[] { 0.5f, -1f },
    };

    /// <summary>The schema 0.2.0 created: every current field except <see cref="LectioVectorRecord.SectionIndex"/>.</summary>
    internal static CollectionSchema LegacySchema(int dimensions)
    {
        CollectionSchema schema = MilvusRecordMapper.CreateSchema(dimensions, Options);
        schema.Fields.Remove(schema.Fields.Single(f => f.Name == MilvusRecordMapper.SectionIndexField));
        return schema;
    }

    [Fact]
    public void CollectionsWithoutSectionIndexStayCompatibleAndReadNull()
    {
        CollectionSchema legacy = LegacySchema(2);
        Assert.Null(MilvusRecordMapper.FindIncompatibility(legacy, 2));
        Assert.False(MilvusRecordMapper.HasOptionalFields(legacy));
        Assert.True(MilvusRecordMapper.HasOptionalFields(MilvusRecordMapper.CreateSchema(2, Options)));

        IReadOnlyList<FieldData> written = MilvusRecordMapper.ToFieldData([Full()], includeOptional: false);
        Assert.DoesNotContain(written, f => f.FieldName == MilvusRecordMapper.SectionIndexField);
        Assert.DoesNotContain(MilvusRecordMapper.SectionIndexField, MilvusRecordMapper.OutputFields(includeVectors: false, includeOptional: false));
        Assert.Contains(MilvusRecordMapper.SectionIndexField, MilvusRecordMapper.OutputFields(includeVectors: false));

        LectioVectorRecord read = Assert.Single(MilvusRecordMapper.ToRecords(written, includeVectors: false, LectioStage.Searching));
        Assert.Null(read.SectionIndex);
        Assert.Equal(4, read.ChunkIndex);
    }

    [Fact]
    public void SectionIndexWithTheWrongTypeIsIncompatible()
    {
        CollectionSchema schema = LegacySchema(2);
        schema.Fields.Add(FieldSchema.CreateVarchar(MilvusRecordMapper.SectionIndexField, 10));
        Assert.Contains(MilvusRecordMapper.SectionIndexField, MilvusRecordMapper.FindIncompatibility(schema, 2));
    }

    [Fact]
    public void RoundTripsEveryField()
    {
        LectioVectorRecord full = Full();
        LectioVectorRecord sparse = new() { Id = "doc:1", Vector = new float[] { 1f, 2f } };

        LectioVectorRecord[] actual = MilvusRecordMapper.ToRecords(
            MilvusRecordMapper.ToFieldData([full, sparse]), includeVectors: true, LectioStage.Indexing);

        Assert.Equal(2, actual.Length);
        AssertSame(full, actual[0]);
        AssertSame(sparse, actual[1]);
        Assert.Null(actual[1].PageNumber);
        Assert.Null(actual[1].SheetName);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("~")]
    [InlineData("~~")]
    [InlineData("~a")]
    [InlineData(" ")]
    public void NullableStringsAreDistinguishable(string? value) =>
        Assert.Equal(value, MilvusRecordMapper.DecodeNullable(MilvusRecordMapper.EncodeNullable(value)));

    [Fact]
    public void SchemaAvoidsFeaturesMissingInMilvus24()
    {
        CollectionSchema schema = MilvusRecordMapper.CreateSchema(2560, Options);

        Assert.Equal(18, schema.Fields.Count);
        Assert.Empty(schema.Functions);
        Assert.False(schema.EnableDynamicFields);
        Assert.All(schema.Fields, f => Assert.False(f.Nullable));
        Assert.All(schema.Fields, f => Assert.False(f.EnableAnalyzer));
        FieldSchema key = Assert.Single(schema.Fields, f => f.IsPrimaryKey);
        Assert.Equal("Id", key.Name);
        Assert.Equal(2560, schema.Fields.Single(f => f.Name == "Vector").Dimension);
        Assert.Null(MilvusRecordMapper.FindIncompatibility(schema, 2560));
        Assert.Contains("2560", MilvusRecordMapper.FindIncompatibility(schema, 1024));
        schema.Fields.Remove(key);
        Assert.Contains("Id", MilvusRecordMapper.FindIncompatibility(schema, 2560));
    }

    [Fact]
    public void LengthLimitCountsUtf8BytesAndDoesNotLeakContent()
    {
        LectioVectorRecord record = Full();
        record.Content = new string('中', 21_845);
        MilvusRecordMapper.Validate(record, 2, Options);

        record.Content += "x";
        LectioException ex = Assert.Throws<LectioException>(() => MilvusRecordMapper.Validate(record, 2, Options));
        Assert.Equal(LectioErrorCodes.VectorStoreFailed, ex.Code);
        Assert.False(ex.IsTransient);
        Assert.Contains("Content", ex.Message);
        Assert.Contains("65536", ex.Message);
        Assert.DoesNotContain("中", ex.Message);
    }

    [Fact]
    public void RejectsTheNullSentinelAsAValue()
    {
        LectioVectorRecord record = Full();
        record.PageNumber = int.MinValue;
        Assert.Throws<ArgumentException>(() => MilvusRecordMapper.Validate(record, 2, Options));
    }

    [Fact]
    public void MalformedResultsFailExplicitly()
    {
        LectioException ex = Assert.Throws<LectioException>(() =>
            MilvusRecordMapper.ToRecords([FieldData.CreateVarChar("Id", ["a"])], includeVectors: false, LectioStage.Searching));
        Assert.Equal(LectioErrorCodes.VectorStoreFailed, ex.Code);
        Assert.Equal(LectioStage.Searching, ex.Stage);
        Assert.Empty(MilvusRecordMapper.ToRecords([], includeVectors: true, LectioStage.Searching));
    }

    internal static void AssertSame(LectioVectorRecord expected, LectioVectorRecord actual)
    {
        Assert.Equal(expected.Vector.ToArray(), actual.Vector.ToArray());
        Assert.Equal(expected.HeadingPath, actual.HeadingPath);
        foreach (System.Reflection.PropertyInfo property in typeof(LectioVectorRecord).GetProperties()
                     .Where(p => p.Name is not ("Vector" or "HeadingPath")))
        {
            Assert.Equal(property.GetValue(expected), property.GetValue(actual));
        }
    }
}
