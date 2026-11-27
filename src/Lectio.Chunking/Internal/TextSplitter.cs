using System.Text;

using Lectio.Abstractions;

namespace Lectio.Chunking.Internal;

internal static class TextSplitter
{
    public static IReadOnlyList<string> SplitIntoBudgetedUnits(
        string text,
        int maxTokens,
        ITokenCounter tokenCounter)
    {
        string normalized = text.Trim();
        if (normalized.Length == 0)
        {
            return [];
        }

        if (tokenCounter.CountTokens(normalized) <= maxTokens)
        {
            return [normalized];
        }

        var paragraphs = SplitParagraphs(normalized);
        var results = new List<string>();

        foreach (string paragraph in paragraphs)
        {
            if (tokenCounter.CountTokens(paragraph) <= maxTokens)
            {
                results.Add(paragraph);
                continue;
            }

            var sentences = SplitSentences(paragraph);
            foreach (string sentence in sentences)
            {
                if (tokenCounter.CountTokens(sentence) <= maxTokens)
                {
                    results.Add(sentence);
                    continue;
                }

                var clauses = SplitClauses(sentence);
                foreach (string clause in clauses)
                {
                    if (tokenCounter.CountTokens(clause) <= maxTokens)
                    {
                        results.Add(clause);
                    }
                    else
                    {
                        results.AddRange(SplitByTokenBudget(clause, maxTokens, tokenCounter));
                    }
                }
            }
        }

        return results;
    }

    public static IReadOnlyList<string> SplitSentences(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        var sentences = new List<string>();
        var current = new StringBuilder();

        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            current.Append(c);

            if (c == '\n')
            {
                FlushSegment(current, sentences);
                continue;
            }

            if (IsCjkSentenceEnder(c))
            {
                // Consume trailing closing quotes/brackets that belong to the sentence.
                while (i + 1 < text.Length && IsClosingPunctuation(text[i + 1]))
                {
                    i++;
                    current.Append(text[i]);
                }

                FlushSegment(current, sentences);
                continue;
            }

            if (IsLatinSentenceEnder(c))
            {
                // Only split when followed by whitespace, end of text, or closing quote + whitespace/end.
                int lookahead = i + 1;
                while (lookahead < text.Length && IsClosingPunctuation(text[lookahead]))
                {
                    lookahead++;
                }

                if (lookahead >= text.Length || char.IsWhiteSpace(text[lookahead]))
                {
                    while (i + 1 < lookahead)
                    {
                        i++;
                        current.Append(text[i]);
                    }

                    FlushSegment(current, sentences);
                }
            }
        }

        FlushSegment(current, sentences);
        return sentences;
    }

    public static IReadOnlyList<string> SplitCodeLines(
        string code,
        string? language,
        int maxTokens,
        ITokenCounter tokenCounter)
    {
        string normalized = code.TrimEnd('\r', '\n');
        string fenceOpen = string.IsNullOrWhiteSpace(language) ? "```" : $"```{language.Trim()}";
        const string fenceClose = "```";

        string fullBlock = $"{fenceOpen}\n{normalized}\n{fenceClose}";
        if (tokenCounter.CountTokens(fullBlock) <= maxTokens)
        {
            return [fullBlock];
        }

        string[] lines = normalized.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        int fenceOverhead = tokenCounter.CountTokens($"{fenceOpen}\n\n{fenceClose}");
        int lineBudget = Math.Max(1, maxTokens - fenceOverhead);

        var chunks = new List<string>();
        var current = new List<string>();
        int currentTokens = 0;

        foreach (string line in lines)
        {
            int lineTokens = tokenCounter.CountTokens(line + "\n");
            if (current.Count > 0 && currentTokens + lineTokens > lineBudget)
            {
                chunks.Add($"{fenceOpen}\n{string.Join('\n', current)}\n{fenceClose}");
                current.Clear();
                currentTokens = 0;
            }

            if (lineTokens > lineBudget && current.Count == 0)
            {
                foreach (string part in SplitByTokenBudget(line, lineBudget, tokenCounter))
                {
                    chunks.Add($"{fenceOpen}\n{part}\n{fenceClose}");
                }
            }
            else
            {
                current.Add(line);
                currentTokens += lineTokens;
            }
        }

        if (current.Count > 0)
        {
            chunks.Add($"{fenceOpen}\n{string.Join('\n', current)}\n{fenceClose}");
        }

        return chunks;
    }

    private static List<string> SplitParagraphs(string text)
    {
        string[] raw = text.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Split("\n\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        var result = new List<string>(raw.Length);
        foreach (string item in raw)
        {
            if (!string.IsNullOrWhiteSpace(item))
            {
                result.Add(item);
            }
        }

        return result;
    }

    private static List<string> SplitClauses(string text)
    {
        var clauses = new List<string>();
        var current = new StringBuilder();

        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            current.Append(c);

            if (c is '，' or '、' or '：' || (c is ',' or ':' && (i + 1 >= text.Length || char.IsWhiteSpace(text[i + 1]))))
            {
                FlushSegment(current, clauses);
            }
        }

        FlushSegment(current, clauses);
        return clauses;
    }

    private static IEnumerable<string> SplitByTokenBudget(string text, int maxTokens, ITokenCounter tokenCounter)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            yield break;
        }

        // Prefer splitting on whitespace words when possible.
        string[] words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length > 1)
        {
            var current = new StringBuilder();
            foreach (string word in words)
            {
                string candidate = current.Length == 0 ? word : $"{current} {word}";
                if (current.Length > 0 && tokenCounter.CountTokens(candidate) > maxTokens)
                {
                    yield return current.ToString();
                    current.Clear();
                }

                if (tokenCounter.CountTokens(word) > maxTokens && current.Length == 0)
                {
                    foreach (string charSlice in SliceByChars(word, maxTokens, tokenCounter))
                    {
                        yield return charSlice;
                    }
                }
                else
                {
                    if (current.Length > 0)
                    {
                        current.Append(' ');
                    }

                    current.Append(word);
                }
            }

            if (current.Length > 0)
            {
                yield return current.ToString();
            }

            yield break;
        }

        foreach (string charSlice in SliceByChars(text, maxTokens, tokenCounter))
        {
            yield return charSlice;
        }
    }

    private static IEnumerable<string> SliceByChars(string text, int maxTokens, ITokenCounter tokenCounter)
    {
        int start = 0;
        while (start < text.Length)
        {
            int low = 1;
            int high = text.Length - start;
            int best = 1;

            while (low <= high)
            {
                int mid = low + ((high - low) / 2);
                string slice = text.Substring(start, mid);
                if (tokenCounter.CountTokens(slice) <= maxTokens)
                {
                    best = mid;
                    low = mid + 1;
                }
                else
                {
                    high = mid - 1;
                }
            }

            // Avoid splitting a surrogate pair in half.
            if (best < text.Length - start && char.IsHighSurrogate(text[start + best - 1]))
            {
                best = Math.Max(1, best - 1);
            }

            yield return text.Substring(start, best);
            start += best;
        }
    }

    private static void FlushSegment(StringBuilder buffer, List<string> target)
    {
        string segment = buffer.ToString().Trim();
        if (segment.Length > 0)
        {
            target.Add(segment);
        }

        buffer.Clear();
    }

    private static bool IsCjkSentenceEnder(char c) => c is '。' or '！' or '？' or '；';

    private static bool IsLatinSentenceEnder(char c) => c is '.' or '!' or '?' or ';';

    private static bool IsClosingPunctuation(char c) =>
        c is '"' or '\'' or ')' or ']' or '}' or '」' or '』' or '》' or '）' or '”' or '’';
}
