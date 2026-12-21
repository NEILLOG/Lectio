using System.Collections;
using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using System.Text;

using Lectio.Rag.Abstractions;

namespace Lectio.Rag;

/// <summary>A translated filter: either a Milvus boolean expression or a constant that needs no server-side filter.</summary>
internal readonly record struct MilvusFilter(string? Expression, bool Constant)
{
    public static readonly MilvusFilter MatchAll = new(null, true);

    public bool MatchesNothing => Expression is null && !Constant;
}

/// <summary>
/// Translates the supported LINQ subset to the boolean expression grammar shared by Milvus 2.4 and 2.6.
/// Anything outside that subset throws <see cref="NotSupportedException"/>.
/// </summary>
internal static class MilvusFilterTranslator
{
    private enum ClauseKind
    {
        Constant,
        Atom,
        And,
        Or,
    }

    private readonly record struct Clause(ClauseKind Kind, string Text, bool Value = false)
    {
        public static Clause Of(bool value) => new(ClauseKind.Constant, string.Empty, value);

        public static Clause Atom(string text) => new(ClauseKind.Atom, text);
    }

    public static MilvusFilter Translate(Expression<Func<LectioVectorRecord, bool>> filter)
    {
        ArgumentNullException.ThrowIfNull(filter);

        Clause clause = Visit(filter.Body, filter.Parameters[0]);
        return clause.Kind == ClauseKind.Constant
            ? new MilvusFilter(null, clause.Value)
            : new MilvusFilter(clause.Text, false);
    }

    public static string KeyIn(IEnumerable<string> keys) =>
        $"{MilvusRecordMapper.KeyField} in [{string.Join(", ", keys.Select(Quote))}]";

    /// <summary>
    /// Emits an ASCII-only literal. Milvus rewrites raw Han characters to four-digit escapes before parsing,
    /// which corrupts supplementary-plane characters, so every non-ASCII character is escaped here instead.
    /// </summary>
    public static string Quote(string value)
    {
        StringBuilder builder = new(value.Length + 2);
        builder.Append('"');
        foreach (Rune rune in value.EnumerateRunes())
        {
            switch (rune.Value)
            {
                case '"' or '\\':
                    builder.Append('\\').Append((char)rune.Value);
                    break;
                case >= 0x20 and < 0x7F:
                    builder.Append((char)rune.Value);
                    break;
                case <= 0xFFFF:
                    builder.Append("\\u").Append(rune.Value.ToString("x4", CultureInfo.InvariantCulture));
                    break;
                default:
                    builder.Append("\\U").Append(rune.Value.ToString("x8", CultureInfo.InvariantCulture));
                    break;
            }
        }

        return builder.Append('"').ToString();
    }

    private static Clause Visit(Expression node, ParameterExpression record) => node switch
    {
        BinaryExpression { NodeType: ExpressionType.AndAlso } and =>
            Combine(Visit(and.Left, record), Visit(and.Right, record), ClauseKind.And),
        BinaryExpression { NodeType: ExpressionType.OrElse } or =>
            Combine(Visit(or.Left, record), Visit(or.Right, record), ClauseKind.Or),
        BinaryExpression { NodeType: ExpressionType.Equal } equal => VisitEqual(equal, record),
        MethodCallExpression { Method.Name: "Contains" } call => VisitContains(call, record),
        ConstantExpression or MemberExpression when node.Type == typeof(bool) && Evaluate(node) is bool value => Clause.Of(value),
        _ => throw Unsupported(node),
    };

    private static Clause Combine(Clause left, Clause right, ClauseKind kind)
    {
        // "false" absorbs AND, "true" absorbs OR; the other constant is the identity element.
        bool absorbing = kind == ClauseKind.Or;
        if (left.Kind == ClauseKind.Constant)
        {
            return left.Value == absorbing ? left : right;
        }

        if (right.Kind == ClauseKind.Constant)
        {
            return right.Value == absorbing ? right : left;
        }

        return new Clause(kind, $"{Wrap(left)} {(kind == ClauseKind.And ? "and" : "or")} {Wrap(right)}");

        string Wrap(Clause clause) =>
            clause.Kind == ClauseKind.Atom || clause.Kind == kind ? clause.Text : $"({clause.Text})";
    }

    private static Clause VisitEqual(BinaryExpression node, ParameterExpression record)
    {
        if (TryGetField(node.Left, record, out string? field, out MilvusFieldKind kind))
        {
            return AnyOf(field!, kind, [Evaluate(node.Right)], node);
        }

        if (TryGetField(node.Right, record, out field, out kind))
        {
            return AnyOf(field!, kind, [Evaluate(node.Left)], node);
        }

        throw Unsupported(node);
    }

    private static Clause VisitContains(MethodCallExpression call, ParameterExpression record)
    {
        Expression source;
        Expression item;
        if (call.Object is not null && call.Object.Type != typeof(string) && call.Arguments.Count == 1)
        {
            (source, item) = (call.Object, call.Arguments[0]);
        }
        else if (call.Object is null
                 && (call.Method.DeclaringType == typeof(Enumerable) || call.Method.DeclaringType == typeof(MemoryExtensions))
                 && (call.Arguments.Count == 2 || (call.Arguments.Count == 3 && Evaluate(call.Arguments[2]) is null)))
        {
            (source, item) = (call.Arguments[0], call.Arguments[1]);
        }
        else
        {
            throw Unsupported(call);
        }

        if (!TryGetField(item, record, out string? field, out MilvusFieldKind kind)
            || Evaluate(source) is not IEnumerable values
            || values is string
            || !UsesDefaultEquality(values))
        {
            throw Unsupported(call);
        }

        return AnyOf(field!, kind, values.Cast<object?>(), call);
    }

    private static Clause AnyOf(string field, MilvusFieldKind kind, IEnumerable<object?> values, Expression node)
    {
        List<string> literals = [];
        foreach (object? value in values)
        {
            if (ToLiteral(kind, value, node) is { } literal && !literals.Contains(literal))
            {
                literals.Add(literal);
            }
        }

        return literals.Count switch
        {
            0 => Clause.Of(false),
            1 => Clause.Atom($"{field} == {literals[0]}"),
            _ => Clause.Atom($"{field} in [{string.Join(", ", literals)}]"),
        };
    }

    /// <summary>Returns null when no stored record can have the value.</summary>
    private static string? ToLiteral(MilvusFieldKind kind, object? value, Expression node) => (kind, value) switch
    {
        (MilvusFieldKind.NullableString, null or string) => Quote(MilvusRecordMapper.EncodeNullable((string?)value)),
        (MilvusFieldKind.String, string text) => Quote(text),
        (MilvusFieldKind.NullableInt32, null) => Format(MilvusRecordMapper.NullInt32),
        (MilvusFieldKind.NullableInt32, MilvusRecordMapper.NullInt32) => null,
        (MilvusFieldKind.NullableInt32 or MilvusFieldKind.Int32, int number) => Format(number),
        (MilvusFieldKind.String or MilvusFieldKind.Int32, null) => null,
        _ => throw Unsupported(node),
    };

    private static string Format(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static bool TryGetField(Expression node, ParameterExpression record, out string? field, out MilvusFieldKind kind)
    {
        // "r.ChunkIndex == nullableInt" lifts the member to int?.
        if (node is UnaryExpression { NodeType: ExpressionType.Convert } convert
            && Nullable.GetUnderlyingType(convert.Type) == convert.Operand.Type)
        {
            node = convert.Operand;
        }

        if (node is MemberExpression member
            && member.Expression == record
            && MilvusRecordMapper.Fields.TryGetValue(member.Member.Name, out kind)
            && kind is not (MilvusFieldKind.Json or MilvusFieldKind.Vector))
        {
            field = member.Member.Name;
            return true;
        }

        field = null;
        kind = default;
        return false;
    }

    /// <summary>Evaluates constants, captured variables, and inline arrays without compiling or running arbitrary code.</summary>
    private static object? Evaluate(Expression node)
    {
        switch (node)
        {
            case ConstantExpression constant:
                return constant.Value;

            case MemberExpression member:
                object? instance = member.Expression is null ? null : Evaluate(member.Expression);
                if (member.Expression is not null && instance is null)
                {
                    throw Unsupported(node);
                }

                return member.Member switch
                {
                    FieldInfo field => field.GetValue(instance),
                    PropertyInfo property => property.GetValue(instance),
                    _ => throw Unsupported(node),
                };

            case NewArrayExpression { NodeType: ExpressionType.NewArrayInit } array:
                return array.Expressions.Select(Evaluate).ToArray();

            // Array-to-span conversions emitted by C# 14 for "array.Contains(member)".
            case MethodCallExpression { Object: null, Arguments.Count: 1 } call
                when IsSpan(call.Type) && call.Method.Name is "op_Implicit" or "AsSpan":
                return Evaluate(call.Arguments[0]);

            case UnaryExpression { NodeType: ExpressionType.Convert } convert when IsSpan(convert.Type):
                return Evaluate(convert.Operand);

            case UnaryExpression { NodeType: ExpressionType.Convert, Method: null } convert:
                object? value = Evaluate(convert.Operand);
                Type target = Nullable.GetUnderlyingType(convert.Type) ?? convert.Type;
                return value is null
                    ? convert.Type.IsValueType && target == convert.Type ? throw Unsupported(node) : null
                    : target.IsInstanceOfType(value) ? value : throw Unsupported(node);

            default:
                throw Unsupported(node);
        }
    }

    private static bool IsSpan(Type type) =>
        type.IsGenericType
        && (type.GetGenericTypeDefinition() == typeof(ReadOnlySpan<>) || type.GetGenericTypeDefinition() == typeof(Span<>));

    /// <summary>Sets and dictionary keys may carry a custom comparer (e.g. case-insensitive) that Milvus cannot reproduce.</summary>
    private static bool UsesDefaultEquality(IEnumerable values) => values switch
    {
        HashSet<string> set => ReferenceEquals(set.Comparer, StringComparer.Ordinal)
            || set.Comparer.Equals(EqualityComparer<string>.Default),
        HashSet<int> set => set.Comparer.Equals(EqualityComparer<int>.Default),
        HashSet<int?> set => set.Comparer.Equals(EqualityComparer<int?>.Default),
        IEnumerable<string?> or IEnumerable<int> or IEnumerable<int?> or object?[] => !IsSetOrKeyCollection(values.GetType()),
        _ => false,
    };

    private static bool IsSetOrKeyCollection(Type type) =>
        type.GetInterfaces().Any(static i => i.IsGenericType
            && (i.GetGenericTypeDefinition() == typeof(ISet<>) || i.GetGenericTypeDefinition() == typeof(IReadOnlySet<>)))
        || type.Name.Contains("KeyCollection", StringComparison.Ordinal)
        || type.Name.Contains("KeyList", StringComparison.Ordinal);

    // Only the node type is reported: the expression text may contain caller data.
    private static NotSupportedException Unsupported(Expression node) => new(
        $"Filter expression of type '{node.NodeType}' is not supported by the Milvus vector store. " +
        "Supported: equality and Contains (any-of) on string and integer fields, combined with && and ||.");
}
