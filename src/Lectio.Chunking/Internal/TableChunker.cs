using System.Net;
using System.Text;
using System.Text.RegularExpressions;

using Lectio.Abstractions;

namespace Lectio.Chunking.Internal;

internal sealed record TableChunkSlice(string Body, int? RowStart, int? RowEnd);

internal static partial class TableChunker
{
    [GeneratedRegex(@"rowspan\s*=\s*[""']?(\d+)[""']?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RowspanRegex();

    [GeneratedRegex(@"<(?:td|th)\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CellOpenTagRegex();

    public static IReadOnlyList<TableChunkSlice> SplitTable(
        TableBlock table,
        int bodyBudget,
        ChunkOptions options,
        ITokenCounter tokenCounter)
    {
        if (table.HasMergedCells && !string.IsNullOrWhiteSpace(table.HtmlRepresentation))
        {
            return SplitHtmlTable(table, bodyBudget, options, tokenCounter);
        }

        return SplitMarkdownTable(table, bodyBudget, options, tokenCounter);
    }

    public static string RenderTableAsSingleText(TableBlock table)
    {
        if (table.HasMergedCells && !string.IsNullOrWhiteSpace(table.HtmlRepresentation))
        {
            return string.IsNullOrWhiteSpace(table.Caption)
                ? table.HtmlRepresentation.Trim()
                : $"{table.Caption.Trim()}\n{table.HtmlRepresentation.Trim()}";
        }

        if (table.Headers.Count == 0 && table.Rows.Count == 0)
        {
            if (!string.IsNullOrWhiteSpace(table.MarkdownRepresentation))
            {
                return string.IsNullOrWhiteSpace(table.Caption)
                    ? table.MarkdownRepresentation.Trim()
                    : $"{table.Caption.Trim()}\n{table.MarkdownRepresentation.Trim()}";
            }

            return table.Caption?.Trim() ?? string.Empty;
        }

        int columnCount = GetColumnCount(table.Headers, table.Rows);
        var sb = new StringBuilder();

        if (!string.IsNullOrWhiteSpace(table.Caption))
        {
            sb.AppendLine(table.Caption.Trim());
        }

        if (table.Headers.Count > 0)
        {
            sb.AppendLine(FormatMarkdownRow(table.Headers, columnCount));
            sb.AppendLine(FormatMarkdownSeparator(columnCount));
        }

        foreach (var row in table.Rows)
        {
            sb.AppendLine(FormatMarkdownRow(row, columnCount));
        }

        return sb.ToString().TrimEnd();
    }

    private static IReadOnlyList<TableChunkSlice> SplitMarkdownTable(
        TableBlock table,
        int bodyBudget,
        ChunkOptions options,
        ITokenCounter tokenCounter)
    {
        if (table.Headers.Count == 0 && table.Rows.Count == 0)
        {
            return SplitFallbackMarkdownRepresentation(table, bodyBudget, options, tokenCounter);
        }

        int columnCount = GetColumnCount(table.Headers, table.Rows);
        string? captionLine = string.IsNullOrWhiteSpace(table.Caption) ? null : table.Caption.Trim();
        string? headerLine = table.Headers.Count > 0 ? FormatMarkdownRow(table.Headers, columnCount) : null;
        string? separatorLine = table.Headers.Count > 0 ? FormatMarkdownSeparator(columnCount) : null;

        if (table.Rows.Count == 0)
        {
            var onlyHeader = new List<string>();
            if (captionLine is not null)
            {
                onlyHeader.Add(captionLine);
            }

            if (headerLine is not null && separatorLine is not null)
            {
                onlyHeader.Add(headerLine);
                onlyHeader.Add(separatorLine);
            }

            return onlyHeader.Count == 0
                ? []
                : [new TableChunkSlice(string.Join('\n', onlyHeader), null, null)];
        }

        int baseRowIndex = table.StartRowIndex ?? 1;
        var slices = new List<TableChunkSlice>();
        int rowIndex = 0;

        while (rowIndex < table.Rows.Count)
        {
            bool isFirstChunk = slices.Count == 0;
            bool includeHeader = headerLine is not null && (options.InjectTableHeaders || isFirstChunk);
            bool includeCaption = captionLine is not null && (options.InjectTableHeaders || isFirstChunk);

            var prefixLines = new List<string>();
            if (includeCaption && captionLine is not null)
            {
                prefixLines.Add(captionLine);
            }

            if (includeHeader && headerLine is not null && separatorLine is not null)
            {
                prefixLines.Add(headerLine);
                prefixLines.Add(separatorLine);
            }

            string prefix = prefixLines.Count > 0 ? string.Join('\n', prefixLines) + "\n" : string.Empty;
            int prefixTokens = prefix.Length > 0 ? tokenCounter.CountTokens(prefix) : 0;
            int rowBudget = Math.Max(1, bodyBudget - prefixTokens);

            int startIdx = rowIndex;
            var chunkRows = new List<string>();
            int accumulatedTokens = 0;

            while (rowIndex < table.Rows.Count)
            {
                string rowText = FormatMarkdownRow(table.Rows[rowIndex], columnCount);
                int rowTokens = tokenCounter.CountTokens(chunkRows.Count == 0 ? rowText : "\n" + rowText);

                if (chunkRows.Count > 0 && accumulatedTokens + rowTokens > rowBudget)
                {
                    break;
                }

                chunkRows.Add(rowText);
                accumulatedTokens += rowTokens;
                rowIndex++;
            }

            int endIdx = rowIndex - 1;
            string body = prefix + string.Join('\n', chunkRows);
            slices.Add(new TableChunkSlice(body, baseRowIndex + startIdx, baseRowIndex + endIdx));
        }

        return slices;
    }

    private static IReadOnlyList<TableChunkSlice> SplitFallbackMarkdownRepresentation(
        TableBlock table,
        int bodyBudget,
        ChunkOptions options,
        ITokenCounter tokenCounter)
    {
        if (string.IsNullOrWhiteSpace(table.MarkdownRepresentation))
        {
            if (!string.IsNullOrWhiteSpace(table.Caption))
            {
                return [new TableChunkSlice(table.Caption.Trim(), null, null)];
            }

            return [];
        }

        string[] lines = table.MarkdownRepresentation
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Trim()
            .Split('\n', StringSplitOptions.RemoveEmptyEntries);

        if (lines.Length == 0)
        {
            return [];
        }

        // Detect standard GFM header + separator on lines 0 and 1.
        bool hasGfmHeader = lines.Length >= 2
            && lines[0].TrimStart().StartsWith('|')
            && IsMarkdownSeparatorLine(lines[1]);

        int dataStartIndex = hasGfmHeader ? 2 : 0;
        if (dataStartIndex >= lines.Length)
        {
            return [new TableChunkSlice(string.Join('\n', lines), null, null)];
        }

        int baseRowIndex = table.StartRowIndex ?? 1;
        var slices = new List<TableChunkSlice>();
        int idx = dataStartIndex;

        while (idx < lines.Length)
        {
            bool isFirstChunk = slices.Count == 0;
            bool includeHeader = hasGfmHeader && (options.InjectTableHeaders || isFirstChunk);
            string prefix = includeHeader ? $"{lines[0]}\n{lines[1]}\n" : string.Empty;
            int prefixTokens = prefix.Length > 0 ? tokenCounter.CountTokens(prefix) : 0;
            int rowBudget = Math.Max(1, bodyBudget - prefixTokens);

            int startDataRow = idx - dataStartIndex;
            var chunkRows = new List<string>();
            int accumulatedTokens = 0;

            while (idx < lines.Length)
            {
                string rowText = lines[idx];
                int rowTokens = tokenCounter.CountTokens(chunkRows.Count == 0 ? rowText : "\n" + rowText);
                if (chunkRows.Count > 0 && accumulatedTokens + rowTokens > rowBudget)
                {
                    break;
                }

                chunkRows.Add(rowText);
                accumulatedTokens += rowTokens;
                idx++;
            }

            int endDataRow = (idx - 1) - dataStartIndex;
            slices.Add(new TableChunkSlice(
                prefix + string.Join('\n', chunkRows),
                baseRowIndex + startDataRow,
                baseRowIndex + endDataRow));
        }

        return slices;
    }

    private static IReadOnlyList<TableChunkSlice> SplitHtmlTable(
        TableBlock table,
        int bodyBudget,
        ChunkOptions options,
        ITokenCounter tokenCounter)
    {
        string html = table.HtmlRepresentation!.Trim();
        var parsed = ParseHtmlTable(html, table.Headers);
        if (parsed is null || parsed.BodyRows.Count == 0)
        {
            string fallback = string.IsNullOrWhiteSpace(table.Caption)
                ? html
                : $"{table.Caption.Trim()}\n{html}";
            int? rowStart = table.Rows.Count > 0 ? (table.StartRowIndex ?? 1) : null;
            int? rowEnd = table.Rows.Count > 0 ? (table.StartRowIndex ?? 1) + table.Rows.Count - 1 : null;
            return [new TableChunkSlice(fallback, rowStart, rowEnd)];
        }

        var rowGroups = GroupByRowspan(parsed.BodyRows);
        int baseRowIndex = table.StartRowIndex ?? 1;
        string? captionPrefix = string.IsNullOrWhiteSpace(table.Caption) ? null : table.Caption.Trim() + "\n";

        var slices = new List<TableChunkSlice>();
        int groupIndex = 0;

        while (groupIndex < rowGroups.Count)
        {
            bool isFirstChunk = slices.Count == 0;
            bool includeHeader = !string.IsNullOrEmpty(parsed.TheadHtml) && (options.InjectTableHeaders || isFirstChunk);
            bool includeCaption = captionPrefix is not null && (options.InjectTableHeaders || isFirstChunk);

            string openWrapper = BuildHtmlOpenWrapper(
                includeCaption ? captionPrefix : null,
                parsed.TableOpenTag,
                parsed.TableHeaderAuxHtml,
                includeHeader ? parsed.TheadHtml : null,
                parsed.TbodyOpenTag);

            const string closeWrapper = "\n</tbody>\n</table>";
            int wrapperTokens = tokenCounter.CountTokens(openWrapper + closeWrapper);
            int rowBudget = Math.Max(1, bodyBudget - wrapperTokens);

            var selectedRows = new List<string>();
            int startRowOffset = rowGroups[groupIndex].StartIndex;
            int endRowOffset = startRowOffset;
            int accumulatedTokens = 0;

            while (groupIndex < rowGroups.Count)
            {
                var group = rowGroups[groupIndex];
                string groupText = string.Join('\n', group.Rows);
                int groupTokens = tokenCounter.CountTokens(selectedRows.Count == 0 ? groupText : "\n" + groupText);

                if (selectedRows.Count > 0 && accumulatedTokens + groupTokens > rowBudget)
                {
                    break;
                }

                // If a single rowspan group itself exceeds rowBudget and has multiple rows,
                // split safely at row boundaries so token limits and valid table tags are preserved.
                if (selectedRows.Count == 0 && groupTokens > rowBudget && group.Rows.Count > 1)
                {
                    var subSlices = SplitOversizedRowGroup(
                        group,
                        baseRowIndex,
                        rowBudget,
                        openWrapper,
                        closeWrapper,
                        tokenCounter);
                    slices.AddRange(subSlices);
                    groupIndex++;
                    selectedRows.Clear();
                    break;
                }

                selectedRows.AddRange(group.Rows);
                endRowOffset = group.EndIndex;
                accumulatedTokens += groupTokens;
                groupIndex++;
            }

            if (selectedRows.Count > 0)
            {
                string body = $"{openWrapper}\n{string.Join('\n', selectedRows)}{closeWrapper}";
                slices.Add(new TableChunkSlice(
                    body,
                    baseRowIndex + startRowOffset,
                    baseRowIndex + endRowOffset));
            }
        }

        return slices;
    }

    private static List<TableChunkSlice> SplitOversizedRowGroup(
        RowGroup group,
        int baseRowIndex,
        int rowBudget,
        string openWrapper,
        string closeWrapper,
        ITokenCounter tokenCounter)
    {
        var results = new List<TableChunkSlice>();
        int idx = 0;

        while (idx < group.Rows.Count)
        {
            int startOffset = group.StartIndex + idx;
            var currentRows = new List<string>();
            int accumulatedTokens = 0;

            while (idx < group.Rows.Count)
            {
                string rowHtml = group.Rows[idx];
                int rowTokens = tokenCounter.CountTokens(currentRows.Count == 0 ? rowHtml : "\n" + rowHtml);

                if (currentRows.Count > 0 && accumulatedTokens + rowTokens > rowBudget)
                {
                    break;
                }

                currentRows.Add(rowHtml);
                accumulatedTokens += rowTokens;
                idx++;
            }

            int endOffset = group.StartIndex + idx - 1;
            string body = $"{openWrapper}\n{string.Join('\n', currentRows)}{closeWrapper}";
            results.Add(new TableChunkSlice(body, baseRowIndex + startOffset, baseRowIndex + endOffset));
        }

        return results;
    }

    private static string BuildHtmlOpenWrapper(
        string? captionPrefix,
        string tableOpenTag,
        string auxHtml,
        string? theadHtml,
        string tbodyOpenTag)
    {
        var sb = new StringBuilder();
        if (!string.IsNullOrEmpty(captionPrefix))
        {
            sb.Append(captionPrefix);
        }

        sb.Append(tableOpenTag);
        if (!string.IsNullOrWhiteSpace(auxHtml))
        {
            sb.Append('\n').Append(auxHtml.Trim());
        }

        if (!string.IsNullOrWhiteSpace(theadHtml))
        {
            sb.Append('\n').Append(theadHtml.Trim());
        }

        sb.Append('\n').Append(tbodyOpenTag);
        return sb.ToString();
    }

    private static List<RowGroup> GroupByRowspan(IReadOnlyList<string> rows)
    {
        var groups = new List<RowGroup>();
        int remainingSpanRows = 0;
        var currentRows = new List<string>();
        int groupStart = 0;

        for (int i = 0; i < rows.Count; i++)
        {
            string rowHtml = rows[i];
            if (currentRows.Count == 0)
            {
                groupStart = i;
            }

            currentRows.Add(rowHtml);
            remainingSpanRows = Math.Max(0, remainingSpanRows - 1);

            foreach (Match cellMatch in CellOpenTagRegex().Matches(rowHtml))
            {
                Match spanMatch = RowspanRegex().Match(cellMatch.Value);
                if (spanMatch.Success && int.TryParse(spanMatch.Groups[1].Value, out int span) && span > 1)
                {
                    remainingSpanRows = Math.Max(remainingSpanRows, span - 1);
                }
            }

            if (remainingSpanRows == 0)
            {
                groups.Add(new RowGroup(groupStart, i, currentRows.ToArray()));
                currentRows.Clear();
            }
        }

        if (currentRows.Count > 0)
        {
            groups.Add(new RowGroup(groupStart, rows.Count - 1, currentRows.ToArray()));
        }

        return groups;
    }

    private static ParsedHtmlTable? ParseHtmlTable(string html, IReadOnlyList<string> fallbackHeaders)
    {
        int tableOpenStart = IndexOfTagOpen(html, "table", 0);
        if (tableOpenStart < 0)
        {
            return null;
        }

        int tableOpenEnd = html.IndexOf('>', tableOpenStart);
        if (tableOpenEnd < 0)
        {
            return null;
        }

        string tableOpenTag = html[tableOpenStart..(tableOpenEnd + 1)];
        int tableCloseStart = FindMatchingTagClose(html, "table", tableOpenStart);
        if (tableCloseStart < 0)
        {
            return null;
        }

        string innerHtml = html[(tableOpenEnd + 1)..tableCloseStart];

        // Extract optional <caption> and <colgroup> elements before thead/tbody.
        var auxBuilder = new StringBuilder();
        ExtractOptionalElement(innerHtml, "caption", out string? captionElement, out string workingHtml);
        if (!string.IsNullOrEmpty(captionElement))
        {
            auxBuilder.AppendLine(captionElement);
        }

        ExtractOptionalElement(workingHtml, "colgroup", out string? colgroupElement, out workingHtml);
        if (!string.IsNullOrEmpty(colgroupElement))
        {
            auxBuilder.AppendLine(colgroupElement);
        }

        ExtractOptionalElement(workingHtml, "thead", out string? theadHtml, out workingHtml);
        ExtractOptionalElement(workingHtml, "tfoot", out _, out workingHtml);

        string tbodyOpenTag = "<tbody>";
        string tbodyInnerHtml;
        int tbodyStart = IndexOfTagOpen(workingHtml, "tbody", 0);
        if (tbodyStart >= 0)
        {
            int tbodyOpenEnd = workingHtml.IndexOf('>', tbodyStart);
            int tbodyCloseStart = FindMatchingTagClose(workingHtml, "tbody", tbodyStart);
            if (tbodyOpenEnd >= 0 && tbodyCloseStart > tbodyOpenEnd)
            {
                tbodyOpenTag = workingHtml[tbodyStart..(tbodyOpenEnd + 1)];
                tbodyInnerHtml = workingHtml[(tbodyOpenEnd + 1)..tbodyCloseStart];
            }
            else
            {
                tbodyInnerHtml = workingHtml;
            }
        }
        else
        {
            tbodyInnerHtml = workingHtml;
        }

        var bodyRows = ExtractTopLevelTrElements(tbodyInnerHtml);

        if (string.IsNullOrWhiteSpace(theadHtml) && fallbackHeaders.Count > 0)
        {
            var thCells = fallbackHeaders.Select(h => $"<th>{WebUtility.HtmlEncode(h)}</th>");
            theadHtml = $"<thead>\n<tr>{string.Concat(thCells)}</tr>\n</thead>";
        }

        return new ParsedHtmlTable(
            tableOpenTag,
            auxBuilder.ToString(),
            theadHtml,
            tbodyOpenTag,
            bodyRows);
    }

    private static List<string> ExtractTopLevelTrElements(string html)
    {
        var rows = new List<string>();
        int cursor = 0;

        while (cursor < html.Length)
        {
            int trStart = IndexOfTagOpen(html, "tr", cursor);
            if (trStart < 0)
            {
                break;
            }

            int trCloseStart = FindMatchingTagClose(html, "tr", trStart);
            if (trCloseStart < 0)
            {
                break;
            }

            int trCloseEnd = html.IndexOf('>', trCloseStart);
            if (trCloseEnd < 0)
            {
                break;
            }

            rows.Add(html[trStart..(trCloseEnd + 1)].Trim());
            cursor = trCloseEnd + 1;
        }

        return rows;
    }

    private static void ExtractOptionalElement(
        string html,
        string tagName,
        out string? extracted,
        out string remaining)
    {
        int start = IndexOfTagOpen(html, tagName, 0);
        if (start < 0)
        {
            extracted = null;
            remaining = html;
            return;
        }

        int closeStart = FindMatchingTagClose(html, tagName, start);
        if (closeStart < 0)
        {
            extracted = null;
            remaining = html;
            return;
        }

        int closeEnd = html.IndexOf('>', closeStart);
        if (closeEnd < 0)
        {
            extracted = null;
            remaining = html;
            return;
        }

        extracted = html[start..(closeEnd + 1)].Trim();
        remaining = string.Concat(html.AsSpan(0, start), html.AsSpan(closeEnd + 1));
    }

    private static int IndexOfTagOpen(string html, string tagName, int startIndex)
    {
        int pos = startIndex;
        while (pos < html.Length)
        {
            int lt = html.IndexOf('<', pos);
            if (lt < 0 || lt + 1 + tagName.Length >= html.Length)
            {
                return -1;
            }

            if (html.AsSpan(lt + 1).StartsWith(tagName, StringComparison.OrdinalIgnoreCase))
            {
                char after = html[lt + 1 + tagName.Length];
                if (after == '>' || char.IsWhiteSpace(after))
                {
                    return lt;
                }
            }

            pos = lt + 1;
        }

        return -1;
    }

    private static int FindMatchingTagClose(string html, string tagName, int openTagStart)
    {
        int depth = 0;
        int pos = openTagStart;

        while (pos < html.Length)
        {
            int lt = html.IndexOf('<', pos);
            if (lt < 0)
            {
                return -1;
            }

            if (lt + 2 + tagName.Length <= html.Length
                && html[lt + 1] == '/'
                && html.AsSpan(lt + 2).StartsWith(tagName, StringComparison.OrdinalIgnoreCase))
            {
                int afterIdx = lt + 2 + tagName.Length;
                if (afterIdx >= html.Length || html[afterIdx] == '>' || char.IsWhiteSpace(html[afterIdx]))
                {
                    depth--;
                    if (depth == 0)
                    {
                        return lt;
                    }
                }
            }
            else if (lt + 1 + tagName.Length < html.Length
                && html.AsSpan(lt + 1).StartsWith(tagName, StringComparison.OrdinalIgnoreCase))
            {
                char after = html[lt + 1 + tagName.Length];
                if (after == '>' || char.IsWhiteSpace(after))
                {
                    depth++;
                }
            }

            pos = lt + 1;
        }

        return -1;
    }

    private static int GetColumnCount(IReadOnlyList<string> headers, IReadOnlyList<IReadOnlyList<string>> rows)
    {
        int maxCols = headers.Count;
        foreach (var row in rows)
        {
            if (row.Count > maxCols)
            {
                maxCols = row.Count;
            }
        }

        return Math.Max(1, maxCols);
    }

    private static string FormatMarkdownRow(IReadOnlyList<string> cells, int columnCount)
    {
        var sb = new StringBuilder();
        sb.Append('|');
        for (int i = 0; i < columnCount; i++)
        {
            string raw = i < cells.Count ? cells[i] : string.Empty;
            string sanitized = raw
                .Replace("\r\n", "<br>", StringComparison.Ordinal)
                .Replace("\n", "<br>", StringComparison.Ordinal)
                .Replace("|", "\\|", StringComparison.Ordinal)
                .Trim();
            sb.Append(' ').Append(sanitized).Append(" |");
        }

        return sb.ToString();
    }

    private static string FormatMarkdownSeparator(int columnCount)
    {
        var sb = new StringBuilder();
        sb.Append('|');
        for (int i = 0; i < columnCount; i++)
        {
            sb.Append(" --- |");
        }

        return sb.ToString();
    }

    private static bool IsMarkdownSeparatorLine(string line)
    {
        string trimmed = line.Trim().Trim('|').Trim();
        if (trimmed.Length == 0)
        {
            return false;
        }

        foreach (char c in trimmed)
        {
            if (c is not ('-' or ':' or '|' or ' '))
            {
                return false;
            }
        }

        return trimmed.Contains('-');
    }

    private sealed record RowGroup(int StartIndex, int EndIndex, IReadOnlyList<string> Rows);

    private sealed record ParsedHtmlTable(
        string TableOpenTag,
        string TableHeaderAuxHtml,
        string? TheadHtml,
        string TbodyOpenTag,
        IReadOnlyList<string> BodyRows);
}
