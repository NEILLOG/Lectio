using System.Net;
using System.Text;
using Lectio.Abstractions;

namespace Lectio.Parsers.OpenSource.Internal;

internal sealed class TableGridCell
{
    public string Text { get; set; } = string.Empty;
    public int ColSpan { get; set; } = 1;
    public int RowSpan { get; set; } = 1;
    public bool IsCovered { get; set; }
    public string ExpandedText { get; set; } = string.Empty;
}

internal static class TableFormattingHelper
{
    public static TableBlock BuildTableBlock(
        TableGridCell[,] grid,
        bool hasMergedCells,
        string? sheetName = null,
        int? startRowIndex = null,
        string? caption = null)
    {
        int rowCount = grid.GetLength(0);
        int colCount = grid.GetLength(1);

        if (rowCount == 0 || colCount == 0)
        {
            return new TableBlock
            {
                SheetName = sheetName,
                Caption = caption,
            };
        }

        string[] headers = ExtractExpandedRow(grid, 0, colCount);
        var dataRows = new List<IReadOnlyList<string>>(Math.Max(0, rowCount - 1));
        for (int r = 1; r < rowCount; r++)
        {
            dataRows.Add(ExtractExpandedRow(grid, r, colCount));
        }

        if (hasMergedCells)
        {
            string html = BuildHtmlTable(grid, rowCount, colCount);
            return new TableBlock
            {
                Headers = headers,
                Rows = dataRows,
                HasMergedCells = true,
                HtmlRepresentation = html,
                SheetName = sheetName,
                StartRowIndex = startRowIndex,
                Caption = caption,
            };
        }

        string markdown = BuildMarkdownTable(headers, dataRows);
        return new TableBlock
        {
            Headers = headers,
            Rows = dataRows,
            HasMergedCells = false,
            MarkdownRepresentation = markdown,
            SheetName = sheetName,
            StartRowIndex = startRowIndex,
            Caption = caption,
        };
    }

    public static void PopulateExpandedValues(TableGridCell[,] grid)
    {
        int rowCount = grid.GetLength(0);
        int colCount = grid.GetLength(1);

        for (int r = 0; r < rowCount; r++)
        {
            for (int c = 0; c < colCount; c++)
            {
                TableGridCell cell = grid[r, c];
                if (cell.IsCovered)
                {
                    continue;
                }

                string value = cell.Text;
                int rowEnd = Math.Min(rowCount, r + Math.Max(1, cell.RowSpan));
                int colEnd = Math.Min(colCount, c + Math.Max(1, cell.ColSpan));

                for (int rr = r; rr < rowEnd; rr++)
                {
                    for (int cc = c; cc < colEnd; cc++)
                    {
                        grid[rr, cc].ExpandedText = value;
                    }
                }
            }
        }
    }

    private static string[] ExtractExpandedRow(TableGridCell[,] grid, int rowIndex, int colCount)
    {
        string[] values = new string[colCount];
        for (int c = 0; c < colCount; c++)
        {
            TableGridCell cell = grid[rowIndex, c];
            values[c] = cell.IsCovered ? cell.ExpandedText : cell.Text;
        }

        return values;
    }

    private static string BuildHtmlTable(TableGridCell[,] grid, int rowCount, int colCount)
    {
        // Keep any rowspan originating in the header section completely inside <thead>.
        int headerRowCount = 1;
        for (int r = 0; r < headerRowCount && r < rowCount; r++)
        {
            for (int c = 0; c < colCount; c++)
            {
                TableGridCell cell = grid[r, c];
                if (!cell.IsCovered && cell.RowSpan > 1)
                {
                    headerRowCount = Math.Max(headerRowCount, Math.Min(rowCount, r + cell.RowSpan));
                }
            }
        }

        var sb = new StringBuilder();
        sb.AppendLine("<table>");

        if (headerRowCount < rowCount)
        {
            sb.AppendLine("<thead>");
            for (int r = 0; r < headerRowCount; r++)
            {
                AppendHtmlRow(sb, grid, r, colCount, "th");
            }

            sb.AppendLine("</thead>");
            sb.AppendLine("<tbody>");
            for (int r = headerRowCount; r < rowCount; r++)
            {
                AppendHtmlRow(sb, grid, r, colCount, "td");
            }

            sb.AppendLine("</tbody>");
        }
        else
        {
            sb.AppendLine("<thead>");
            for (int r = 0; r < rowCount; r++)
            {
                AppendHtmlRow(sb, grid, r, colCount, "th");
            }

            sb.AppendLine("</thead>");
            sb.AppendLine("<tbody>");
            sb.AppendLine("</tbody>");
        }

        sb.Append("</table>");
        return sb.ToString();
    }

    private static void AppendHtmlRow(StringBuilder sb, TableGridCell[,] grid, int rowIndex, int colCount, string tagName)
    {
        sb.Append("<tr>");
        for (int c = 0; c < colCount; c++)
        {
            TableGridCell cell = grid[rowIndex, c];
            if (cell.IsCovered)
            {
                continue;
            }

            sb.Append('<').Append(tagName);
            if (cell.ColSpan > 1)
            {
                sb.Append(" colspan=\"").Append(cell.ColSpan).Append('"');
            }

            if (cell.RowSpan > 1)
            {
                sb.Append(" rowspan=\"").Append(cell.RowSpan).Append('"');
            }

            sb.Append('>');
            sb.Append(EncodeHtmlCell(cell.Text));
            sb.Append("</").Append(tagName).Append('>');
        }

        sb.AppendLine("</tr>");
    }

    private static string EncodeHtmlCell(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        string normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        string encoded = WebUtility.HtmlEncode(normalized);
        return encoded.Replace("\n", "<br/>", StringComparison.Ordinal);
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
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .Replace("|", "\\|", StringComparison.Ordinal)
            .Replace("\n", "<br>", StringComparison.Ordinal)
            .Trim();
    }
}
