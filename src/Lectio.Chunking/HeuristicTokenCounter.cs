using System.Text;

using Lectio.Abstractions;

namespace Lectio.Chunking;

/// <summary>
/// Lightweight, zero-dependency heuristic <see cref="ITokenCounter"/> implementation that estimates
/// token counts using character-script weights (~1.5 tokens per CJK character and ~0.25 tokens per ASCII/Latin character).
/// </summary>
public sealed class HeuristicTokenCounter : ITokenCounter
{
    private const double CjkTokensPerChar = 1.5;
    private const double DefaultTokensPerChar = 0.25;

    /// <inheritdoc />
    public int CountTokens(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        if (text.Length == 0)
        {
            return 0;
        }

        double total = 0.0;
        foreach (Rune rune in text.EnumerateRunes())
        {
            total += IsCjkRune(rune.Value) ? CjkTokensPerChar : DefaultTokensPerChar;
        }

        return (int)Math.Ceiling(total);
    }

    private static bool IsCjkRune(int codePoint)
    {
        return (codePoint >= 0x4E00 && codePoint <= 0x9FFF)   // CJK Unified Ideographs
            || (codePoint >= 0x3400 && codePoint <= 0x4DBF)   // CJK Unified Ideographs Extension A
            || (codePoint >= 0xF900 && codePoint <= 0xFAFF)   // CJK Compatibility Ideographs
            || (codePoint >= 0x3000 && codePoint <= 0x303F)   // CJK Symbols and Punctuation
            || (codePoint >= 0x3040 && codePoint <= 0x30FF)   // Hiragana & Katakana
            || (codePoint >= 0xAC00 && codePoint <= 0xD7AF)   // Hangul Syllables
            || (codePoint >= 0xFF00 && codePoint <= 0xFFEF)   // Halfwidth and Fullwidth Forms
            || (codePoint >= 0x20000 && codePoint <= 0x2EBEF); // CJK Extensions B-F
    }
}
