using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;

using Lectio.Rag.Abstractions;

namespace Lectio.Rag;

/// <summary>
/// Splits the filters of a <see cref="RetrievalRequest"/> into an expression evaluated by the vector store
/// and custom metadata conditions evaluated on the recalled records.
/// </summary>
internal sealed class RetrievalFilter
{
    private static readonly MethodInfo EnumerableContains = typeof(Enumerable)
        .GetMethods(BindingFlags.Public | BindingFlags.Static)
        .Single(static m => m.Name == nameof(Enumerable.Contains) && m.GetParameters().Length == 2);

    private static readonly Dictionary<string, PropertyInfo> PushedDownProperties = new[]
    {
        nameof(LectioVectorRecord.KnowledgeBaseId),
        nameof(LectioVectorRecord.DocumentId),
        nameof(LectioVectorRecord.FileName),
        nameof(LectioVectorRecord.DocumentKind),
        nameof(LectioVectorRecord.SheetName),
        nameof(LectioVectorRecord.PageNumber),
        nameof(LectioVectorRecord.SlideNumber),
        nameof(LectioVectorRecord.ChunkIndex),
    }.ToDictionary(static name => name, static name => typeof(LectioVectorRecord).GetProperty(name)!, StringComparer.OrdinalIgnoreCase);

    private readonly List<KeyValuePair<string, IReadOnlyList<string>>> _metadataConditions = [];

    private RetrievalFilter()
    {
    }

    /// <summary>
    /// Gets a value indicating whether no record can match, so the vector store need not be queried.
    /// </summary>
    public bool MatchesNothing { get; private set; }

    public Expression<Func<LectioVectorRecord, bool>>? VectorFilter { get; private set; }

    public bool HasMetadataConditions => _metadataConditions.Count > 0;

    public static RetrievalFilter Create(RetrievalRequest request)
    {
        RetrievalFilter filter = new();
        ParameterExpression parameter = Expression.Parameter(typeof(LectioVectorRecord), "r");
        List<Expression> predicates = [];

        string? knowledgeBaseId = string.IsNullOrWhiteSpace(request.KnowledgeBaseId) ? null : request.KnowledgeBaseId.Trim();
        if (knowledgeBaseId is not null)
        {
            filter.Add(nameof(LectioVectorRecord.KnowledgeBaseId), [knowledgeBaseId], parameter, predicates);
        }

        foreach ((string key, string value) in request.Filters ?? new Dictionary<string, string>())
        {
            bool repeatsKnowledgeBase = knowledgeBaseId is not null &&
                string.Equals(key?.Trim(), nameof(LectioVectorRecord.KnowledgeBaseId), StringComparison.OrdinalIgnoreCase) &&
                string.Equals(knowledgeBaseId, value, StringComparison.Ordinal);

            if (!repeatsKnowledgeBase)
            {
                filter.Add(key, [value], parameter, predicates);
            }
        }

        foreach ((string key, IReadOnlyList<string> values) in request.AnyOfFilters ?? new Dictionary<string, IReadOnlyList<string>>())
        {
            filter.Add(key, values ?? [], parameter, predicates);
        }

        if (!filter.MatchesNothing && predicates.Count > 0)
        {
            filter.VectorFilter = Expression.Lambda<Func<LectioVectorRecord, bool>>(
                predicates.Aggregate(Expression.AndAlso),
                parameter);
        }

        return filter;
    }

    public bool MatchesMetadata(LectioVectorRecord record)
    {
        if (_metadataConditions.Count == 0)
        {
            return true;
        }

        IReadOnlyDictionary<string, string> metadata = record.GetMetadata();
        return _metadataConditions.All(condition =>
            metadata.TryGetValue(condition.Key, out string? actual) &&
            condition.Value.Contains(actual, StringComparer.Ordinal));
    }

    private void Add(string? key, IReadOnlyList<string> values, ParameterExpression parameter, List<Expression> predicates)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return;
        }

        key = key.Trim();
        if (values.Count == 0)
        {
            MatchesNothing = true;
            return;
        }

        if (!PushedDownProperties.TryGetValue(key, out PropertyInfo? property))
        {
            _metadataConditions.Add(new KeyValuePair<string, IReadOnlyList<string>>(key, values));
            return;
        }

        MemberExpression member = Expression.Property(parameter, property);
        if (property.PropertyType == typeof(string))
        {
            predicates.Add(BuildAnyOf(member, values.Distinct(StringComparer.Ordinal).ToArray()));
            return;
        }

        int[] numbers = values
            .Select(static v => int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) ? parsed : (int?)null)
            .OfType<int>()
            .Distinct()
            .ToArray();

        if (numbers.Length == 0)
        {
            // A constant-false expression cannot be translated by most vector store connectors.
            MatchesNothing = true;
        }
        else if (property.PropertyType == typeof(int?))
        {
            predicates.Add(BuildAnyOf(member, numbers.Select(static n => (int?)n).ToArray()));
        }
        else
        {
            predicates.Add(BuildAnyOf(member, numbers));
        }
    }

    private static Expression BuildAnyOf<T>(MemberExpression member, T[] values) => values.Length == 1
        ? Expression.Equal(member, Expression.Constant(values[0], typeof(T)))
        : Expression.Call(EnumerableContains.MakeGenericMethod(typeof(T)), Expression.Constant(values, typeof(T[])), member);
}
