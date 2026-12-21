using System.Text.Json;
using System.Text.RegularExpressions;

using Lectio.Abstractions;
using Lectio.Rag;
using Lectio.Rag.Abstractions;

using Milvus.Client;

namespace Lectio.Rag.Milvus.Tests;

/// <summary>
/// Turns <see cref="FakeMilvusGateway"/> into a store that keeps rows in their Milvus encoding and evaluates
/// the filters the pipelines produce (<c>==</c> and <c>in</c> joined by <c>and</c>); anything else fails the test.
/// </summary>
internal static partial class RowStoringMilvusGateway
{
    public static FakeMilvusGateway Create()
    {
        Dictionary<string, LectioVectorRecord> rows = new(StringComparer.Ordinal);
        FakeMilvusGateway gateway = new() { Exists = false };

        gateway.OnUpsert = fields =>
        {
            foreach (LectioVectorRecord record in MilvusRecordMapper.ToRecords(fields, includeVectors: true, LectioStage.Indexing))
            {
                rows[record.Id] = record;
            }
        };
        gateway.OnDelete = expression =>
        {
            foreach (LectioVectorRecord record in Matching(expression))
            {
                rows.Remove(record.Id);
            }
        };
        gateway.OnQuery = (expression, parameters) =>
            MilvusRecordMapper.ToFieldData([.. Matching(expression).Skip(parameters.Offset ?? 0).Take(parameters.Limit!.Value)]);
        gateway.OnSearch = (expression, vector, limit) =>
        {
            (LectioVectorRecord Record, float Score)[] hits = Matching(expression)
                .Select(r => (r, Cosine(r.Vector.ToArray(), vector.ToArray())))
                .OrderByDescending(static h => h.Item2)
                .Take(limit)
                .ToArray();
            return new MilvusSearchPage(
                [.. hits.Select(static h => h.Record.Id)],
                [.. hits.Select(static h => h.Score)],
                MilvusRecordMapper.ToFieldData([.. hits.Select(static h => h.Record)]));
        };
        return gateway;

        LectioVectorRecord[] Matching(string? expression) => [.. rows.Values.Where(r => Evaluate(expression, r))];
    }

    private static float Cosine(float[] a, float[] b) =>
        a.Zip(b, static (x, y) => x * y).Sum() / MathF.Sqrt(a.Sum(static x => x * x) * b.Sum(static x => x * x));

    private static bool Evaluate(string? expression, LectioVectorRecord record)
    {
        if (string.IsNullOrEmpty(expression))
        {
            return true;
        }

        Dictionary<string, object> stored = MilvusRecordMapper.ToFieldData([record]).ToDictionary(
            static f => f.FieldName!,
            static f => f switch
            {
                FieldData<string> text => (object)text.Data[0],
                FieldData<int> number => number.Data[0],
                _ => f,
            },
            StringComparer.Ordinal);

        return expression.Split(" and ").All(term =>
        {
            Match match = Term().Match(term);
            Assert.True(match.Success, $"The fake cannot evaluate '{term}'.");

            using JsonDocument operand = JsonDocument.Parse(match.Groups["value"].Value);
            IEnumerable<JsonElement> values = match.Groups["op"].Value == "in" ? operand.RootElement.EnumerateArray() : [operand.RootElement];
            object actual = stored[match.Groups["field"].Value];
            return values.Any(v => actual is int number ? v.GetInt32() == number : v.GetString() == (string)actual);
        });
    }

    [GeneratedRegex("""^(?<field>\w+) (?<op>==|in) (?<value>.+)$""", RegexOptions.Singleline)]
    private static partial Regex Term();
}
