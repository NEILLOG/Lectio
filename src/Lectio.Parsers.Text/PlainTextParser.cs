using System.Collections.Frozen;
using System.Globalization;
using System.Text;
using Lectio.Abstractions;
using Lectio.Parsers.Text.Internal;

namespace Lectio.Parsers.Text;

/// <summary>
/// Parses plain text, log, Markdown, and source/configuration code files into a unified <see cref="ParsedDocument"/>.
/// Automatically detects character encodings (including UTF-8 and Big5) with or without a BOM.
/// </summary>
public sealed class PlainTextParser : IDocumentParser
{
    private static readonly IReadOnlyList<string> Extensions =
    [
        ".txt",
        ".md",
        ".markdown",
        ".json",
        ".xml",
        ".yaml",
        ".yml",
        ".log",
        ".cs",
        ".py",
        ".ts",
        ".js",
        ".sql",
    ];

    private static readonly FrozenDictionary<string, string> CodeLanguages =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [".json"] = "json",
            [".xml"] = "xml",
            [".yaml"] = "yaml",
            [".yml"] = "yaml",
            [".cs"] = "csharp",
            [".py"] = "python",
            [".ts"] = "typescript",
            [".js"] = "javascript",
            [".sql"] = "sql",
        }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    private readonly TextParserOptions _options;

    /// <summary>
    /// Initializes a new instance of <see cref="PlainTextParser"/> with optional configuration.
    /// </summary>
    /// <param name="options">Optional parser options controlling size limits, fallback encoding, and priority.</param>
    public PlainTextParser(TextParserOptions? options = null)
    {
        _options = options ?? new TextParserOptions();
    }

    /// <inheritdoc />
    public IReadOnlyList<string> SupportedExtensions => Extensions;

    /// <inheritdoc />
    public int Priority => _options.Priority;

    /// <inheritdoc />
    public ParserCapabilities Capabilities => ParserCapabilities.None;

    /// <inheritdoc />
    public async Task<ParsedDocument> ParseAsync(
        Stream content,
        ParseRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        long maxBytes = request.MaxFileSizeBytes ?? _options.MaxFileSizeBytes;
        byte[] rawBytes = await StreamReadHelper
            .ReadBytesWithLimitAsync(content, maxBytes, request.FileName, cancellationToken)
            .ConfigureAwait(false);

        EncodingDetector.DecodedText decoded = EncodingDetector.Decode(rawBytes, _options.FallbackEncoding);
        string extension = MetadataHelper.GetNormalizedExtension(request.FileName);

        IReadOnlyList<DocumentSection> sections;
        if (CodeLanguages.TryGetValue(extension, out string? language))
        {
            sections = ParseCodeDocument(decoded.Text, language);
        }
        else if (extension is ".md" or ".markdown")
        {
            sections = ParseMarkdownDocument(decoded.Text);
        }
        else
        {
            sections = ParsePlainTextDocument(decoded.Text);
        }

        IReadOnlyList<string> warnings = decoded.Warning is null ? [] : [decoded.Warning];
        IReadOnlyDictionary<string, string> metadata = MetadataHelper.BuildMetadata(
            request.Metadata,
            [
                new KeyValuePair<string, string>("encoding", decoded.Encoding.WebName),
                new KeyValuePair<string, string>("hasBom", decoded.HasBom ? "true" : "false"),
                new KeyValuePair<string, string>("fileSizeBytes", rawBytes.Length.ToString(CultureInfo.InvariantCulture)),
            ]);

        return new ParsedDocument
        {
            FileName = request.FileName,
            FileExtension = extension,
            DocumentKind = DocumentKind.Text,
            Metadata = metadata,
            Sections = sections,
            Warnings = warnings,
            ParserName = nameof(PlainTextParser),
        };
    }

    private static IReadOnlyList<DocumentSection> ParseCodeDocument(string text, string language)
    {
        if (string.IsNullOrEmpty(text))
        {
            return [];
        }

        string trimmed = text.TrimEnd('\n');
        return
        [
            new DocumentSection
            {
                Blocks = [new CodeBlock(trimmed, language)],
            },
        ];
    }

    private static IReadOnlyList<DocumentSection> ParsePlainTextDocument(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        string[] lines = text.Split('\n');
        var blocks = new List<DocumentBlock>();
        var currentParagraph = new List<string>();

        foreach (string rawLine in lines)
        {
            string line = rawLine.TrimEnd();
            if (string.IsNullOrWhiteSpace(line))
            {
                FlushParagraph(currentParagraph, blocks);
                continue;
            }

            currentParagraph.Add(line);
        }

        FlushParagraph(currentParagraph, blocks);

        if (blocks.Count == 0)
        {
            return [];
        }

        return
        [
            new DocumentSection
            {
                Blocks = blocks,
            },
        ];
    }

    private static IReadOnlyList<DocumentSection> ParseMarkdownDocument(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        string[] lines = text.Split('\n');
        var sections = new List<DocumentSection>();
        var headingStack = new List<(int Level, string Text)>();
        var currentBlocks = new List<DocumentBlock>();
        var currentParagraph = new List<string>();
        string? currentTitle = null;
        IReadOnlyList<string> currentHeadingPath = [];

        int index = 0;
        while (index < lines.Length)
        {
            string line = lines[index];

            if (TryParseFenceStart(line, out char fenceChar, out int fenceLength, out string? language))
            {
                FlushParagraph(currentParagraph, currentBlocks);

                var codeLines = new List<string>();
                index++;
                while (index < lines.Length && !IsFenceEnd(lines[index], fenceChar, fenceLength))
                {
                    codeLines.Add(lines[index]);
                    index++;
                }

                currentBlocks.Add(new CodeBlock(string.Join('\n', codeLines), language));
                index++;
                continue;
            }

            if (TryParseHeading(line, out int level, out string headingText))
            {
                FlushParagraph(currentParagraph, currentBlocks);
                FlushSection(currentTitle, currentHeadingPath, currentBlocks, sections);

                while (headingStack.Count > 0 && headingStack[^1].Level >= level)
                {
                    headingStack.RemoveAt(headingStack.Count - 1);
                }

                headingStack.Add((level, headingText));
                currentTitle = headingText;
                currentHeadingPath = headingStack.Select(static h => h.Text).ToArray();
                currentBlocks = [new HeadingBlock(level, headingText)];
                index++;
                continue;
            }

            if (TryParseMarkdownTable(lines, index, out TableBlock? tableBlock, out int nextIndex))
            {
                FlushParagraph(currentParagraph, currentBlocks);
                currentBlocks.Add(tableBlock);
                index = nextIndex;
                continue;
            }

            if (string.IsNullOrWhiteSpace(line))
            {
                FlushParagraph(currentParagraph, currentBlocks);
                index++;
                continue;
            }

            if (IsListItem(line))
            {
                FlushParagraph(currentParagraph, currentBlocks);
                currentBlocks.Add(new ParagraphBlock(line.Trim(), isListItem: true));
                index++;
                continue;
            }

            currentParagraph.Add(line.TrimEnd());
            index++;
        }

        FlushParagraph(currentParagraph, currentBlocks);
        FlushSection(currentTitle, currentHeadingPath, currentBlocks, sections);

        return sections;
    }

    private static void FlushParagraph(List<string> paragraphLines, List<DocumentBlock> blocks)
    {
        if (paragraphLines.Count == 0)
        {
            return;
        }

        string text = string.Join('\n', paragraphLines).Trim();
        if (text.Length > 0)
        {
            blocks.Add(new ParagraphBlock(text));
        }

        paragraphLines.Clear();
    }

    private static void FlushSection(
        string? title,
        IReadOnlyList<string> headingPath,
        List<DocumentBlock> blocks,
        List<DocumentSection> sections)
    {
        if (blocks.Count == 0)
        {
            return;
        }

        sections.Add(new DocumentSection
        {
            Title = title,
            HeadingPath = headingPath,
            Blocks = blocks.ToArray(),
        });
    }

    private static bool TryParseFenceStart(
        string line,
        out char fenceChar,
        out int fenceLength,
        out string? language)
    {
        fenceChar = default;
        fenceLength = 0;
        language = null;

        ReadOnlySpan<char> span = line.AsSpan();
        int indent = CountLeadingSpaces(span);
        if (indent > 3 || indent >= span.Length)
        {
            return false;
        }

        char candidate = span[indent];
        if (candidate is not ('`' or '~'))
        {
            return false;
        }

        int pos = indent;
        while (pos < span.Length && span[pos] == candidate)
        {
            pos++;
        }

        int count = pos - indent;
        if (count < 3)
        {
            return false;
        }

        ReadOnlySpan<char> info = span[pos..].Trim();
        if (candidate == '`' && info.Contains('`'))
        {
            return false;
        }

        fenceChar = candidate;
        fenceLength = count;

        if (!info.IsEmpty)
        {
            int spaceIdx = info.IndexOfAny(' ', '\t');
            ReadOnlySpan<char> langToken = spaceIdx >= 0 ? info[..spaceIdx] : info;
            language = langToken.ToString();
        }

        return true;
    }

    private static bool IsFenceEnd(string line, char fenceChar, int minLength)
    {
        ReadOnlySpan<char> span = line.AsSpan();
        int indent = CountLeadingSpaces(span);
        if (indent > 3 || indent >= span.Length)
        {
            return false;
        }

        int pos = indent;
        while (pos < span.Length && span[pos] == fenceChar)
        {
            pos++;
        }

        if (pos - indent < minLength)
        {
            return false;
        }

        return span[pos..].IsWhiteSpace();
    }

    private static bool TryParseHeading(string line, out int level, out string text)
    {
        level = 0;
        text = string.Empty;

        ReadOnlySpan<char> span = line.AsSpan();
        int indent = CountLeadingSpaces(span);
        if (indent > 3 || indent >= span.Length || span[indent] != '#')
        {
            return false;
        }

        int pos = indent;
        while (pos < span.Length && span[pos] == '#')
        {
            pos++;
        }

        int hashes = pos - indent;
        if (hashes is < 1 or > 6)
        {
            return false;
        }

        if (pos < span.Length && span[pos] is not (' ' or '\t'))
        {
            return false;
        }

        ReadOnlySpan<char> content = span[pos..].Trim();
        if (content.EndsWith('#'))
        {
            int trimmedEnd = content.Length;
            while (trimmedEnd > 0 && content[trimmedEnd - 1] == '#')
            {
                trimmedEnd--;
            }

            if (trimmedEnd == 0 || content[trimmedEnd - 1] is ' ' or '\t')
            {
                content = content[..trimmedEnd].TrimEnd();
            }
        }

        level = hashes;
        text = content.ToString();
        return text.Length > 0;
    }

    private static bool IsListItem(string line)
    {
        ReadOnlySpan<char> span = line.AsSpan().TrimStart();
        if (span.Length < 2)
        {
            return false;
        }

        if (span[0] is '-' or '*' or '+' && span[1] is ' ' or '\t')
        {
            return true;
        }

        int digits = 0;
        while (digits < span.Length && char.IsAsciiDigit(span[digits]))
        {
            digits++;
        }

        return digits > 0 &&
               digits + 1 < span.Length &&
               span[digits] is '.' or ')' &&
               span[digits + 1] is ' ' or '\t';
    }

    private static bool TryParseMarkdownTable(
        string[] lines,
        int startIndex,
        out TableBlock tableBlock,
        out int nextIndex)
    {
        tableBlock = null!;
        nextIndex = startIndex;

        if (startIndex + 1 >= lines.Length)
        {
            return false;
        }

        string headerLine = lines[startIndex];
        string separatorLine = lines[startIndex + 1];

        if (!headerLine.Contains('|', StringComparison.Ordinal) ||
            !IsMarkdownSeparatorRow(separatorLine, out int separatorColumns))
        {
            return false;
        }

        string[] headers = SplitMarkdownRow(headerLine);
        if (headers.Length == 0 || headers.Length != separatorColumns)
        {
            return false;
        }

        var rows = new List<IReadOnlyList<string>>();
        int idx = startIndex + 2;
        while (idx < lines.Length)
        {
            string rowLine = lines[idx];
            if (string.IsNullOrWhiteSpace(rowLine) || !rowLine.Contains('|', StringComparison.Ordinal))
            {
                break;
            }

            string[] rawCells = SplitMarkdownRow(rowLine);
            string[] normalizedRow = new string[headers.Length];
            for (int c = 0; c < headers.Length; c++)
            {
                normalizedRow[c] = c < rawCells.Length ? rawCells[c] : string.Empty;
            }

            rows.Add(normalizedRow);
            idx++;
        }

        var markdownLines = new List<string>(2 + rows.Count)
        {
            headerLine.Trim(),
            separatorLine.Trim(),
        };
        for (int i = startIndex + 2; i < idx; i++)
        {
            markdownLines.Add(lines[i].Trim());
        }

        tableBlock = new TableBlock
        {
            Headers = headers,
            Rows = rows,
            HasMergedCells = false,
            MarkdownRepresentation = string.Join('\n', markdownLines),
            StartRowIndex = rows.Count > 0 ? 2 : null,
        };
        nextIndex = idx;
        return true;
    }

    private static bool IsMarkdownSeparatorRow(string line, out int columnCount)
    {
        columnCount = 0;
        if (!line.Contains('|', StringComparison.Ordinal))
        {
            return false;
        }

        string[] cells = SplitMarkdownRow(line);
        if (cells.Length == 0)
        {
            return false;
        }

        foreach (string cell in cells)
        {
            ReadOnlySpan<char> span = cell.AsSpan().Trim();
            if (span.IsEmpty)
            {
                return false;
            }

            int start = span[0] == ':' ? 1 : 0;
            int end = span[^1] == ':' ? span.Length - 1 : span.Length;
            if (end <= start)
            {
                return false;
            }

            for (int i = start; i < end; i++)
            {
                if (span[i] != '-')
                {
                    return false;
                }
            }
        }

        columnCount = cells.Length;
        return true;
    }

    private static string[] SplitMarkdownRow(string line)
    {
        ReadOnlySpan<char> span = line.AsSpan().Trim();
        if (span.StartsWith('|'))
        {
            span = span[1..];
        }

        if (span.EndsWith('|') && !(span.Length >= 2 && span[^2] == '\\'))
        {
            span = span[..^1];
        }

        var cells = new List<string>();
        var current = new StringBuilder();
        for (int i = 0; i < span.Length; i++)
        {
            char ch = span[i];
            if (ch == '\\' && i + 1 < span.Length && span[i + 1] == '|')
            {
                current.Append('|');
                i++;
                continue;
            }

            if (ch == '|')
            {
                cells.Add(current.ToString().Trim());
                current.Clear();
                continue;
            }

            current.Append(ch);
        }

        cells.Add(current.ToString().Trim());
        return [.. cells];
    }

    private static int CountLeadingSpaces(ReadOnlySpan<char> span)
    {
        int count = 0;
        while (count < span.Length && span[count] == ' ')
        {
            count++;
        }

        return count;
    }
}
