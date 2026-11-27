using System.Globalization;
using System.Text;
using Lectio.Abstractions;
using Lectio.Parsers.Text.Internal;

namespace Lectio.Parsers.Text;

/// <summary>
/// Parses comma-separated (CSV) and tab-separated (TSV) text files into structured <see cref="TableBlock"/> nodes
/// with automatic encoding detection, delimiter detection, and RFC 4180 quote escaping support.
/// </summary>
public sealed class CsvParser : IDocumentParser
{
    private static readonly IReadOnlyList<string> Extensions = [".csv"];

    private readonly TextParserOptions _options;

    /// <summary>
    /// Initializes a new instance of <see cref="CsvParser"/> with optional configuration.
    /// </summary>
    /// <param name="options">Optional parser options controlling size limits, fallback encoding, and priority.</param>
    public CsvParser(TextParserOptions? options = null)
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

        char delimiter = DetectDelimiter(decoded.Text, request.ContentType, extension);
        List<List<string>> parsedRows = ParseDelimitedRows(decoded.Text, delimiter);

        IReadOnlyList<DocumentSection> sections = BuildSections(parsedRows);

        IReadOnlyList<string> warnings = decoded.Warning is null ? [] : [decoded.Warning];
        IReadOnlyDictionary<string, string> metadata = MetadataHelper.BuildMetadata(
            request.Metadata,
            [
                new KeyValuePair<string, string>("encoding", decoded.Encoding.WebName),
                new KeyValuePair<string, string>("delimiter", delimiter == '\t' ? "\\t" : ","),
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
            ParserName = nameof(CsvParser),
        };
    }

    private static char DetectDelimiter(string text, string? contentType, string extension)
    {
        if (string.IsNullOrEmpty(text))
        {
            return IsTsvHint(contentType, extension) ? '\t' : ',';
        }

        var commaCounts = new List<int>(10);
        var tabCounts = new List<int>(10);

        bool inQuotes = false;
        int commasInRow = 0;
        int tabsInRow = 0;
        bool rowHasContent = false;

        for (int i = 0; i < text.Length; i++)
        {
            char ch = text[i];

            if (ch == '"')
            {
                rowHasContent = true;
                if (inQuotes && i + 1 < text.Length && text[i + 1] == '"')
                {
                    i++;
                }
                else
                {
                    inQuotes = !inQuotes;
                }

                continue;
            }

            if (!inQuotes)
            {
                if (ch == ',')
                {
                    commasInRow++;
                    rowHasContent = true;
                    continue;
                }

                if (ch == '\t')
                {
                    tabsInRow++;
                    rowHasContent = true;
                    continue;
                }

                if (ch == '\n')
                {
                    if (rowHasContent)
                    {
                        commaCounts.Add(commasInRow);
                        tabCounts.Add(tabsInRow);
                        if (commaCounts.Count >= 10)
                        {
                            break;
                        }
                    }

                    commasInRow = 0;
                    tabsInRow = 0;
                    rowHasContent = false;
                    continue;
                }
            }

            rowHasContent = true;
        }

        if (rowHasContent && commaCounts.Count < 10)
        {
            commaCounts.Add(commasInRow);
            tabCounts.Add(tabsInRow);
        }

        int commaScore = ScoreDelimiter(commaCounts);
        int tabScore = ScoreDelimiter(tabCounts);

        if (tabScore == commaScore)
        {
            return IsTsvHint(contentType, extension) && tabCounts.Sum() >= commaCounts.Sum()
                ? '\t'
                : ',';
        }

        return tabScore > commaScore ? '\t' : ',';
    }

    private static int ScoreDelimiter(List<int> counts)
    {
        if (counts.Count == 0)
        {
            return 0;
        }

        int nonZeroLines = 0;
        int totalDelimiters = 0;
        foreach (int count in counts)
        {
            if (count > 0)
            {
                nonZeroLines++;
                totalDelimiters += count;
            }
        }

        if (nonZeroLines == 0)
        {
            return 0;
        }

        int firstNonZero = counts.First(static c => c > 0);
        bool allConsistent = counts.All(c => c == firstNonZero);
        int consistencyBonus = counts.Count > 1 && allConsistent ? 1000 : 0;

        return consistencyBonus + (nonZeroLines * 100) + totalDelimiters;
    }

    private static bool IsTsvHint(string? contentType, string extension) =>
        extension == ".tsv" ||
        (!string.IsNullOrEmpty(contentType) &&
         contentType.Contains("tab-separated-values", StringComparison.OrdinalIgnoreCase));

    private static List<List<string>> ParseDelimitedRows(string text, char delimiter)
    {
        var rows = new List<List<string>>();
        if (string.IsNullOrEmpty(text))
        {
            return rows;
        }

        var currentRow = new List<string>();
        var currentField = new StringBuilder();
        bool inQuotes = false;
        bool fieldHasQuotes = false;

        for (int i = 0; i < text.Length; i++)
        {
            char ch = text[i];

            if (inQuotes)
            {
                if (ch == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"')
                    {
                        currentField.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    currentField.Append(ch);
                }

                continue;
            }

            if (ch == '"' && currentField.Length == 0)
            {
                inQuotes = true;
                fieldHasQuotes = true;
                continue;
            }

            if (ch == delimiter)
            {
                currentRow.Add(currentField.ToString());
                currentField.Clear();
                fieldHasQuotes = false;
                continue;
            }

            if (ch == '\n')
            {
                if (currentRow.Count > 0 || currentField.Length > 0 || fieldHasQuotes)
                {
                    currentRow.Add(currentField.ToString());
                    rows.Add(currentRow);
                }

                currentRow = [];
                currentField.Clear();
                fieldHasQuotes = false;
                continue;
            }

            currentField.Append(ch);
        }

        if (currentRow.Count > 0 || currentField.Length > 0 || fieldHasQuotes)
        {
            currentRow.Add(currentField.ToString());
            rows.Add(currentRow);
        }

        return rows;
    }

    private static IReadOnlyList<DocumentSection> BuildSections(List<List<string>> parsedRows)
    {
        if (parsedRows.Count == 0)
        {
            return [];
        }

        int maxColumns = 0;
        foreach (List<string> row in parsedRows)
        {
            if (row.Count > maxColumns)
            {
                maxColumns = row.Count;
            }
        }

        if (maxColumns == 0)
        {
            return [];
        }

        string[] headers = PadRow(parsedRows[0], maxColumns);
        var dataRows = new List<IReadOnlyList<string>>(Math.Max(0, parsedRows.Count - 1));
        for (int i = 1; i < parsedRows.Count; i++)
        {
            dataRows.Add(PadRow(parsedRows[i], maxColumns));
        }

        string markdown = BuildMarkdownTable(headers, dataRows);

        var tableBlock = new TableBlock
        {
            Headers = headers,
            Rows = dataRows,
            HasMergedCells = false,
            MarkdownRepresentation = markdown,
            StartRowIndex = dataRows.Count > 0 ? 2 : null,
        };

        return
        [
            new DocumentSection
            {
                Blocks = [tableBlock],
            },
        ];
    }

    private static string[] PadRow(List<string> row, int columnCount)
    {
        string[] padded = new string[columnCount];
        for (int i = 0; i < columnCount; i++)
        {
            padded[i] = i < row.Count ? row[i] : string.Empty;
        }

        return padded;
    }

    private static string BuildMarkdownTable(string[] headers, List<IReadOnlyList<string>> rows)
    {
        var sb = new StringBuilder();
        AppendMarkdownRow(sb, headers);
        sb.Append('\n');

        sb.Append('|');
        for (int i = 0; i < headers.Length; i++)
        {
            sb.Append(" --- |");
        }

        foreach (IReadOnlyList<string> row in rows)
        {
            sb.Append('\n');
            AppendMarkdownRow(sb, row);
        }

        return sb.ToString();
    }

    private static void AppendMarkdownRow(StringBuilder sb, IReadOnlyList<string> cells)
    {
        sb.Append('|');
        foreach (string cell in cells)
        {
            sb.Append(' ');
            sb.Append(EscapeMarkdownCell(cell));
            sb.Append(" |");
        }
    }

    private static string EscapeMarkdownCell(string cell)
    {
        if (string.IsNullOrEmpty(cell))
        {
            return string.Empty;
        }

        return cell
            .Replace("|", "\\|", StringComparison.Ordinal)
            .Replace("\n", "<br>", StringComparison.Ordinal);
    }
}
