using System.Globalization;
using System.Text;

using Lectio.Abstractions;

namespace Lectio.Rag;

internal static class InternalSectionMarkdownRenderer
{
    public static string ResolvePageOrSheetKey(DocumentSection section, int sectionIndex)
    {
        ArgumentNullException.ThrowIfNull(section);

        if (!string.IsNullOrWhiteSpace(section.SheetName))
        {
            return section.SheetName.Trim();
        }

        if (section.SlideNumber.HasValue)
        {
            return section.SlideNumber.Value.ToString(CultureInfo.InvariantCulture);
        }

        if (section.PageNumber.HasValue)
        {
            return section.PageNumber.Value.ToString(CultureInfo.InvariantCulture);
        }

        return (sectionIndex + 1).ToString(CultureInfo.InvariantCulture);
    }

    public static string RenderSection(DocumentSection section, int sectionIndex)
    {
        ArgumentNullException.ThrowIfNull(section);

        StringBuilder sb = new();

        string heading = BuildSectionHeading(section, sectionIndex);
        sb.Append("## ").AppendLine(heading);
        sb.AppendLine();

        if (section.HeadingPath.Count > 0)
        {
            sb.Append("> ").AppendLine(string.Join(" > ", section.HeadingPath));
            sb.AppendLine();
        }

        foreach (DocumentBlock block in section.Blocks)
        {
            RenderBlock(sb, block);
        }

        if (!string.IsNullOrWhiteSpace(section.VisionDescription))
        {
            sb.AppendLine("### Vision Description");
            sb.AppendLine();
            sb.AppendLine(section.VisionDescription.Trim());
            sb.AppendLine();
        }

        if (!string.IsNullOrWhiteSpace(section.SpeakerNotes))
        {
            sb.AppendLine("### Speaker Notes");
            sb.AppendLine();
            sb.AppendLine(section.SpeakerNotes.Trim());
            sb.AppendLine();
        }

        return sb.ToString().TrimEnd();
    }

    private static string BuildSectionHeading(DocumentSection section, int sectionIndex)
    {
        if (!string.IsNullOrWhiteSpace(section.Title))
        {
            return section.Title.Trim();
        }

        if (section.SlideNumber.HasValue)
        {
            return $"Slide {section.SlideNumber.Value.ToString(CultureInfo.InvariantCulture)}";
        }

        if (section.PageNumber.HasValue)
        {
            return $"Page {section.PageNumber.Value.ToString(CultureInfo.InvariantCulture)}";
        }

        if (!string.IsNullOrWhiteSpace(section.SheetName))
        {
            return $"Sheet: {section.SheetName.Trim()}";
        }

        return $"Section {(sectionIndex + 1).ToString(CultureInfo.InvariantCulture)}";
    }

    private static void RenderBlock(StringBuilder sb, DocumentBlock block)
    {
        switch (block)
        {
            case HeadingBlock heading:
                int level = Math.Clamp(heading.Level, 1, 6);
                sb.Append('#', level).Append(' ').AppendLine(heading.Text.Trim());
                sb.AppendLine();
                break;

            case ParagraphBlock paragraph:
                RenderParagraph(sb, paragraph);
                break;

            case CodeBlock code:
                string lang = string.IsNullOrWhiteSpace(code.Language) ? string.Empty : code.Language.Trim();
                sb.Append("```").AppendLine(lang);
                sb.AppendLine(code.Code.TrimEnd('\r', '\n'));
                sb.AppendLine("```");
                sb.AppendLine();
                break;

            case TableBlock table:
                RenderTable(sb, table);
                break;

            case ImageBlock image:
                RenderImage(sb, image);
                break;
        }
    }

    private static void RenderParagraph(StringBuilder sb, ParagraphBlock paragraph)
    {
        string text = paragraph.Text.Trim();
        if (text.Length == 0)
        {
            return;
        }

        if (paragraph.IsListItem && !StartsWithListMarker(text))
        {
            sb.Append("- ").AppendLine(text);
        }
        else
        {
            sb.AppendLine(text);
        }

        sb.AppendLine();
    }

    private static void RenderTable(StringBuilder sb, TableBlock table)
    {
        if (!string.IsNullOrWhiteSpace(table.Caption))
        {
            sb.Append("**").Append(table.Caption.Trim()).AppendLine("**");
            sb.AppendLine();
        }

        if (table.HasMergedCells && !string.IsNullOrWhiteSpace(table.HtmlRepresentation))
        {
            sb.AppendLine(table.HtmlRepresentation.Trim());
            sb.AppendLine();
            return;
        }

        if (!string.IsNullOrWhiteSpace(table.MarkdownRepresentation))
        {
            sb.AppendLine(table.MarkdownRepresentation.Trim());
            sb.AppendLine();
            return;
        }

        if (table.Headers.Count > 0 || table.Rows.Count > 0)
        {
            int colCount = Math.Max(
                table.Headers.Count,
                table.Rows.Count > 0 ? table.Rows.Max(static r => r.Count) : 0);

            if (colCount > 0)
            {
                IReadOnlyList<string> headerCells = table.Headers.Count > 0
                    ? table.Headers
                    : Enumerable.Repeat(string.Empty, colCount).ToArray();

                AppendMarkdownTableRow(sb, headerCells, colCount);
                sb.Append('|');
                for (int c = 0; c < colCount; c++)
                {
                    sb.Append(" --- |");
                }

                sb.AppendLine();

                foreach (IReadOnlyList<string> row in table.Rows)
                {
                    AppendMarkdownTableRow(sb, row, colCount);
                }

                sb.AppendLine();
                return;
            }
        }

        if (!string.IsNullOrWhiteSpace(table.HtmlRepresentation))
        {
            sb.AppendLine(table.HtmlRepresentation.Trim());
            sb.AppendLine();
        }
    }

    private static void RenderImage(StringBuilder sb, ImageBlock image)
    {
        List<string> details = [];
        if (!string.IsNullOrWhiteSpace(image.Caption))
        {
            details.Add($"Caption: {image.Caption.Trim()}");
        }

        if (!string.IsNullOrWhiteSpace(image.AltText))
        {
            details.Add($"Alt: {image.AltText.Trim()}");
        }

        if (details.Count > 0 || !string.IsNullOrWhiteSpace(image.VisionDescription))
        {
            sb.Append("> **[Image]**");
            if (details.Count > 0)
            {
                sb.Append(' ').Append(string.Join(" | ", details));
            }

            sb.AppendLine();
            sb.AppendLine();
        }

        if (!string.IsNullOrWhiteSpace(image.VisionDescription))
        {
            sb.AppendLine(image.VisionDescription.Trim());
            sb.AppendLine();
        }
    }

    private static void AppendMarkdownTableRow(StringBuilder sb, IReadOnlyList<string> cells, int columnCount)
    {
        sb.Append('|');
        for (int c = 0; c < columnCount; c++)
        {
            string cell = c < cells.Count ? cells[c] : string.Empty;
            string escaped = cell
                .Replace("\r\n", " ", StringComparison.Ordinal)
                .Replace("\n", "<br>", StringComparison.Ordinal)
                .Replace("|", "\\|", StringComparison.Ordinal)
                .Trim();
            sb.Append(' ').Append(escaped).Append(" |");
        }

        sb.AppendLine();
    }

    private static bool StartsWithListMarker(string text)
    {
        if (text.StartsWith("- ", StringComparison.Ordinal) ||
            text.StartsWith("* ", StringComparison.Ordinal) ||
            text.StartsWith("+ ", StringComparison.Ordinal))
        {
            return true;
        }

        int i = 0;
        while (i < text.Length && char.IsAsciiDigit(text[i]))
        {
            i++;
        }

        return i > 0 && i + 1 < text.Length && (text[i] is '.' or ')') && text[i + 1] == ' ';
    }
}
