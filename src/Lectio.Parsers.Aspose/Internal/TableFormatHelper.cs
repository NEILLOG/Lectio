using System.Net;
using System.Text;
using Lectio.Abstractions;

namespace Lectio.Parsers.Aspose.Internal;

internal sealed record TableCellEntry(string Text, int RowSpan = 1, int ColSpan = 1);

internal static class TableFormatHelper
{
    public static TableBlock? BuildTableBlock(
        IReadOnlyList<IReadOnlyList<TableCellEntry?>> grid,
        string? sheetName = null,
        int baseOneBasedRowIndex = 1,
        int explicitHeaderRowCount = 0,
        string? caption = null)
    {
        int rowCount = grid.Count;
        if (rowCount == 0)
        {
            return null;
        }

        int colCount = 0;
        bool hasMergedCells = false;
        bool hasNonEmptyContent = false;

        foreach (IReadOnlyList<TableCellEntry?> row in grid)
        {
            if (row.Count > colCount)
            {
                colCount = row.Count;
            }

            foreach (TableCellEntry? cell in row)
            {
                if (cell is null)
                {
                    continue;
                }

                if (cell.RowSpan > 1 || cell.ColSpan > 1)
                {
                    hasMergedCells = true;
                }

                if (!string.IsNullOrWhiteSpace(cell.Text))
                {
                    hasNonEmptyContent = true;
                }
            }
        }

        if (colCount == 0 || !hasNonEmptyContent)
        {
            return null;
        }

        if (!hasMergedCells)
        {
            return BuildSimpleTable(grid, colCount, sheetName, baseOneBasedRowIndex, caption);
        }

        return BuildMergedHtmlTable(grid, colCount, sheetName, baseOneBasedRowIndex, explicitHeaderRowCount, caption);
    }

    private static TableBlock BuildSimpleTable(
        IReadOnlyList<IReadOnlyList<TableCellEntry?>> grid,
        int colCount,
        string? sheetName,
        int baseOneBasedRowIndex,
        string? caption)
    {
        string[] headers = ExtractFlatRow(grid[0], colCount);
        var dataRows = new List<IReadOnlyList<string>>(Math.Max(0, grid.Count - 1));
        for (int r = 1; r < grid.Count; r++)
        {
            dataRows.Add(ExtractFlatRow(grid[r], colCount));
        }

        string markdown = BuildMarkdownTable(headers, dataRows);

        return new TableBlock
        {
            Headers = headers,
            Rows = dataRows,
            HasMergedCells = false,
            HtmlRepresentation = null,
            MarkdownRepresentation = markdown,
            SheetName = sheetName,
            StartRowIndex = dataRows.Count > 0 ? baseOneBasedRowIndex + 1 : null,
            Caption = caption,
        };
    }

    private static TableBlock BuildMergedHtmlTable(
        IReadOnlyList<IReadOnlyList<TableCellEntry?>> grid,
        int colCount,
        string? sheetName,
        int baseOneBasedRowIndex,
        int explicitHeaderRowCount,
        string? caption)
    {
        int headerRowCount = ResolveHeaderRowCount(grid, explicitHeaderRowCount);
        string[] headers = headerRowCount > 0
            ? ExtractFlatRowWithSpanPropagation(grid[0], colCount)
            : [];

        var dataRows = new List<IReadOnlyList<string>>(Math.Max(0, grid.Count - headerRowCount));
        for (int r = headerRowCount; r < grid.Count; r++)
        {
            dataRows.Add(ExtractFlatRowWithSpanPropagation(grid[r], colCount));
        }

        var sb = new StringBuilder();
        sb.AppendLine("<table>");

        if (headerRowCount > 0)
        {
            sb.AppendLine("<thead>");
            for (int r = 0; r < headerRowCount; r++)
            {
                AppendHtmlRow(sb, grid[r], isHeader: true);
            }

            sb.AppendLine("</thead>");
        }

        if (headerRowCount < grid.Count)
        {
            sb.AppendLine("<tbody>");
            for (int r = headerRowCount; r < grid.Count; r++)
            {
                AppendHtmlRow(sb, grid[r], isHeader: false);
            }

            sb.AppendLine("</tbody>");
        }

        sb.Append("</table>");

        return new TableBlock
        {
            Headers = headers,
            Rows = dataRows,
            HasMergedCells = true,
            HtmlRepresentation = sb.ToString(),
            MarkdownRepresentation = null,
            SheetName = sheetName,
            StartRowIndex = dataRows.Count > 0 ? baseOneBasedRowIndex + headerRowCount : null,
            Caption = caption,
        };
    }

    private static int ResolveHeaderRowCount(
        IReadOnlyList<IReadOnlyList<TableCellEntry?>> grid,
        int explicitHeaderRowCount)
    {
        int rowCount = grid.Count;
        if (rowCount < 2)
        {
            return 0;
        }

        if (explicitHeaderRowCount > 0 &&
            explicitHeaderRowCount < rowCount &&
            !AnyCellCrossesRowBoundary(grid, explicitHeaderRowCount))
        {
            return explicitHeaderRowCount;
        }

        if (!AnyCellCrossesRowBoundary(grid, 1))
        {
            return 1;
        }

        if (rowCount >= 3 && !AnyCellCrossesRowBoundary(grid, 2))
        {
            return 2;
        }

        return 0;
    }

    private static bool AnyCellCrossesRowBoundary(
        IReadOnlyList<IReadOnlyList<TableCellEntry?>> grid,
        int boundaryRowIndex)
    {
        for (int r = 0; r < boundaryRowIndex; r++)
        {
            foreach (TableCellEntry? cell in grid[r])
            {
                if (cell is not null && r + cell.RowSpan > boundaryRowIndex)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static void AppendHtmlRow(StringBuilder sb, IReadOnlyList<TableCellEntry?> row, bool isHeader)
    {
        string tag = isHeader ? "th" : "td";
        sb.Append("<tr>");

        foreach (TableCellEntry? cell in row)
        {
            if (cell is null)
            {
                continue;
            }

            sb.Append('<').Append(tag);
            if (cell.ColSpan > 1)
            {
                sb.Append(" colspan=\"").Append(cell.ColSpan).Append('"');
            }

            if (cell.RowSpan > 1)
            {
                sb.Append(" rowspan=\"").Append(cell.RowSpan).Append('"');
            }

            sb.Append('>');
            sb.Append(WebUtility.HtmlEncode(cell.Text));
            sb.Append("</").Append(tag).Append('>');
        }

        sb.AppendLine("</tr>");
    }

    private static string[] ExtractFlatRow(IReadOnlyList<TableCellEntry?> row, int colCount)
    {
        string[] values = new string[colCount];
        for (int c = 0; c < colCount; c++)
        {
            values[c] = c < row.Count && row[c] is not null ? row[c]!.Text : string.Empty;
        }

        return values;
    }

    private static string[] ExtractFlatRowWithSpanPropagation(IReadOnlyList<TableCellEntry?> row, int colCount)
    {
        string[] values = new string[colCount];
        for (int c = 0; c < row.Count && c < colCount; c++)
        {
            TableCellEntry? cell = row[c];
            if (cell is null)
            {
                continue;
            }

            values[c] = cell.Text;
            for (int spanOffset = 1; spanOffset < cell.ColSpan && c + spanOffset < colCount; spanOffset++)
            {
                values[c + spanOffset] = string.Empty;
            }
        }

        for (int c = 0; c < colCount; c++)
        {
            values[c] ??= string.Empty;
        }

        return values;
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
            .Replace("\r\n", "<br>", StringComparison.Ordinal)
            .Replace("\n", "<br>", StringComparison.Ordinal)
            .Replace("|", "\\|", StringComparison.Ordinal)
            .Trim();
    }
}
