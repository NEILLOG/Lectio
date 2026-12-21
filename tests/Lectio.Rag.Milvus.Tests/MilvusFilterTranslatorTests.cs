using System.Linq.Expressions;

using Lectio.Rag;
using Lectio.Rag.Abstractions;

namespace Lectio.Rag.Milvus.Tests;

public sealed class MilvusFilterTranslatorTests
{
    private static string? Text(Expression<Func<LectioVectorRecord, bool>> filter) =>
        MilvusFilterTranslator.Translate(filter).Expression;

    private static MilvusFilter Filter(Expression<Func<LectioVectorRecord, bool>> filter) => MilvusFilterTranslator.Translate(filter);

    [Fact]
    public void TranslatesEqualityAgainstConstantsAndCapturedVariables()
    {
        string kb = "kb-1";
        int index = 3;
        int? page = 7;

        Assert.Equal("KnowledgeBaseId == \"kb-1\"", Text(r => r.KnowledgeBaseId == kb));
        Assert.Equal("KnowledgeBaseId == \"kb-1\"", Text(r => kb == r.KnowledgeBaseId));
        Assert.Equal("ChunkIndex == 3", Text(r => r.ChunkIndex == index));
        Assert.Equal("ChunkIndex == 7", Text(r => r.ChunkIndex == page));
        Assert.Equal("PageNumber == 7", Text(r => r.PageNumber == page));
        Assert.Equal("PageNumber == 5", Text(r => r.PageNumber == 5));
    }

    [Fact]
    public void ParenthesizesMixedAndOr()
    {
        Assert.Equal(
            "KnowledgeBaseId == \"a\" and (DocumentId == \"x\" or DocumentId == \"y\") and ChunkIndex == 1",
            Text(r => r.KnowledgeBaseId == "a" && (r.DocumentId == "x" || r.DocumentId == "y") && r.ChunkIndex == 1));
        Assert.Equal(
            "(KnowledgeBaseId == \"a\" and ChunkIndex == 1) or ChunkIndex == 2",
            Text(r => (r.KnowledgeBaseId == "a" && r.ChunkIndex == 1) || r.ChunkIndex == 2));
    }

    [Fact]
    public void TranslatesAnyOfInEveryCompilerForm()
    {
        string[] array = ["a", "b", "a"];
        List<string> list = ["a", "b"];
        IReadOnlyCollection<string> collection = ["a", "b"];
        HashSet<string> set = new(StringComparer.Ordinal) { "a", "b" };
        int?[] pages = [1, null];
        const string expected = "DocumentKind in [\"a\", \"b\"]";

        Assert.Equal(expected, Text(r => array.Contains(r.DocumentKind)));
        Assert.Equal(expected, Text(r => Enumerable.Contains(array, r.DocumentKind)));
        Assert.Equal(expected, Text(r => list.Contains(r.DocumentKind)));
        Assert.Equal(expected, Text(r => collection.Contains(r.DocumentKind)));
        Assert.Equal(expected, Text(r => set.Contains(r.DocumentKind)));
        Assert.Equal(expected, Text(r => new[] { "a", "b" }.Contains(r.DocumentKind)));
        Assert.Equal("PageNumber in [1, -2147483648]", Text(r => pages.Contains(r.PageNumber)));
        Assert.Equal("DocumentKind == \"a\"", Text(r => new[] { "a" }.Contains(r.DocumentKind)));
    }

    [Fact]
    public void EmptyAnyOfMatchesNothing()
    {
        string[] none = [];
        Assert.True(Filter(r => none.Contains(r.FileName)).MatchesNothing);
        Assert.True(Filter(r => r.KnowledgeBaseId == "a" && none.Contains(r.FileName)).MatchesNothing);
        Assert.Equal("KnowledgeBaseId == \"a\"", Text(r => r.KnowledgeBaseId == "a" || none.Contains(r.FileName)));
    }

    [Fact]
    public void FoldsConstantsTheRetrievalPipelineEmitsForUnparsableIntegers()
    {
        ParameterExpression r = Expression.Parameter(typeof(LectioVectorRecord), "r");
        Expression kb = Expression.Equal(Expression.Property(r, "KnowledgeBaseId"), Expression.Constant("a"));

        Assert.True(MilvusFilterTranslator.Translate(
            Expression.Lambda<Func<LectioVectorRecord, bool>>(Expression.AndAlso(kb, Expression.Constant(false)), r)).MatchesNothing);
        Assert.Equal(MilvusFilter.MatchAll, Filter(_ => true));
    }

    [Fact]
    public void NullComparisonsUseStorageRepresentation()
    {
        string? missing = null;
        Assert.Equal("PageNumber == -2147483648", Text(r => r.PageNumber == null));
        Assert.Equal("SheetName == \"\"", Text(r => r.SheetName == missing));
        Assert.Equal("SheetName == \"~\"", Text(r => r.SheetName == ""));
        Assert.True(Filter(r => r.DocumentId == missing).MatchesNothing);
        Assert.True(Filter(r => r.PageNumber == int.MinValue).MatchesNothing);
    }

    [Theory]
    [InlineData("a\" or Id != \"", "\"a\\\" or Id != \\\"\"")]
    [InlineData("back\\slash\\", "\"back\\\\slash\\\\\"")]
    [InlineData("it's", "\"it's\"")]
    [InlineData("a\r\n\t\0b", "\"a\\u000d\\u000a\\u0009\\u0000b\"")]
    [InlineData("中文", "\"\\u4e2d\\u6587\"")]
    [InlineData("\U00020000", "\"\\U00020000\"")]
    public void QuotesValuesAsAsciiLiterals(string value, string expected)
    {
        Assert.Equal(expected, MilvusFilterTranslator.Quote(value));
        Assert.Equal($"FileName == {expected}", Text(r => r.FileName == value));
    }

    [Fact]
    public void UnsupportedExpressionsThrow()
    {
        string secret = "top-secret";
        string[] values = ["a"];
        HashSet<string> ignoreCase = new(StringComparer.OrdinalIgnoreCase) { "a" };
        Dictionary<string, int> map = new(StringComparer.OrdinalIgnoreCase) { ["a"] = 1 };
        Expression<Func<LectioVectorRecord, bool>>[] filters =
        [
            r => r.FileName != secret,
            r => !(r.FileName == secret),
            r => r.ChunkIndex > 1,
            r => r.ChunkIndex == 1L,
            r => r.FileName.StartsWith(secret),
            r => r.Content.Contains(secret),
            r => secret.Contains(r.FileName),
            r => r.FileName.ToLower() == secret,
            r => r.FileName == secret.ToLower(),
            r => r.FileName == r.DocumentId,
            r => r.HeadingPath.Contains(secret),
            r => r.PageNumber.HasValue,
            r => r.PageNumber!.Value == 1,
            r => values.Contains(r.FileName, StringComparer.OrdinalIgnoreCase),
            r => ignoreCase.Contains(r.FileName),
            r => map.Keys.Contains(r.FileName),
            r => r.KnowledgeBaseId == "a" & r.ChunkIndex == 1,
        ];

        foreach (Expression<Func<LectioVectorRecord, bool>> filter in filters)
        {
            NotSupportedException ex = Assert.Throws<NotSupportedException>(() => MilvusFilterTranslator.Translate(filter));
            Assert.DoesNotContain(secret, ex.Message);
        }
    }
}
