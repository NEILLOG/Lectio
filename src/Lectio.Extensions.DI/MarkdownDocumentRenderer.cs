using System.Globalization;
using System.Text;
using Lectio.Abstractions;

namespace Lectio.Extensions.DI;

/// <summary>
/// Renders a <see cref="ParsedDocument"/> intermediate model into a human-readable Markdown inspection report
/// (used by <c>Lectio.Cli</c> to produce <c>parsed.md</c> and useful for debugging parser and vision output).
/// </summary>
public static class MarkdownDocumentRenderer
{
    /// <summary>
    /// Converts the specified <see cref="ParsedDocument"/> to a formatted Markdown string.
    /// </summary>
    /// <param name="document">The parsed document to render.</param>
    /// <returns>Human-readable Markdown containing headers, metadata, warnings, sections, blocks, vision descriptions, and speaker notes.</returns>
    public static string Render(ParsedDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        var sb = new StringBuilder();
        sb.Append("# ").AppendLine(document.FileName);
        sb.AppendLine();

        sb.Append("- **File Extension**: `").Append(document.FileExtension).AppendLine("`");
        sb.Append("- **Document Kind**: ").AppendLine(document.DocumentKind.ToString());
        sb.Append("- **Parser**: ").AppendLine(string.IsNullOrWhiteSpace(document.ParserName) ? "Unknown" : document.ParserName);
        sb.Append("- **Sections**: ").AppendLine(document.Sections.Count.ToString(CultureInfo.InvariantCulture));
        sb.AppendLine();

        if (document.Metadata.Count > 0)
        {
            sb.AppendLine("## Metadata");
            sb.AppendLine();
            foreach (KeyValuePair<string, string> entry in document.Metadata)
            {
                sb.Append("- **").Append(entry.Key).Append("**: ").AppendLine(entry.Value);
            }

            sb.AppendLine();
        }

        if (document.Warnings.Count > 0)
        {
            sb.AppendLine("## Warnings");
            sb.AppendLine();
            foreach (string warning in document.Warnings)
            {
                sb.Append("- ").AppendLine(warning);
            }

            sb.AppendLine();
        }

        if (document.Sections.Count > 0)
        {
            for (int i = 0; i < document.Sections.Count; i++)
            {
                RenderSection(sb, document.Sections[i], i + 1);
            }
        }
        else
        {
            sb.AppendLine("_No sections extracted._");
            sb.AppendLine();
        }

        return sb.ToString().TrimEnd() + Environment.NewLine;
    }

    private static void RenderSection(StringBuilder sb, DocumentSection section, int sectionIndex)
    {
        sb.AppendLine("---");
        sb.AppendLine();

        string heading = BuildSectionHeading(section, sectionIndex);
        sb.Append("## ").AppendLine(heading);
        sb.AppendLine();

        var sectionMeta = new List<string>();
        if (section.PageNumber.HasValue)
        {
            sectionMeta.Add($"Page: {section.PageNumber.Value}");
        }

        if (section.SlideNumber.HasValue)
        {
            sectionMeta.Add($"Slide: {section.SlideNumber.Value}");
        }

        if (!string.IsNullOrWhiteSpace(section.SheetName))
        {
            sectionMeta.Add($"Sheet: {section.SheetName}");
        }

        if (section.HeadingPath.Count > 0)
        {
            sectionMeta.Add($"HeadingPath: {string.Join(" > ", section.HeadingPath)}");
        }

        if (section.NeedsVisionFallback)
        {
            sectionMeta.Add("NeedsVisionFallback: true");
        }

        if (section.TextDensity.HasValue)
        {
            sectionMeta.Add($"TextDensity: {section.TextDensity.Value.ToString("0.####", CultureInfo.InvariantCulture)}");
        }

        if (sectionMeta.Count > 0)
        {
            sb.Append("> ").AppendLine(string.Join(" | ", sectionMeta));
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
    }

    private static string BuildSectionHeading(DocumentSection section, int sectionIndex)
    {
        if (!string.IsNullOrWhiteSpace(section.Title))
        {
            return $"Section {sectionIndex}: {section.Title.Trim()}";
        }

        if (section.SlideNumber.HasValue)
        {
            return $"Slide {section.SlideNumber.Value}";
        }

        if (section.PageNumber.HasValue)
        {
            return $"Page {section.PageNumber.Value}";
        }

        if (!string.IsNullOrWhiteSpace(section.SheetName))
        {
            return $"Sheet: {section.SheetName.Trim()}";
        }

        return $"Section {sectionIndex}";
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
                if (table.Headers.Count > 0)
                {
                    AppendMarkdownTableRow(sb, table.Headers, colCount);
                }
                else
                {
                    AppendMarkdownTableRow(sb, Enumerable.Repeat(string.Empty, colCount).ToArray(), colCount);
                }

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
        var details = new List<string>();
        if (!string.IsNullOrWhiteSpace(image.Caption))
        {
            details.Add($"Caption: {image.Caption.Trim()}");
        }

        if (!string.IsNullOrWhiteSpace(image.AltText))
        {
            details.Add($"Alt: {image.AltText.Trim()}");
        }

        if (!string.IsNullOrWhiteSpace(image.MimeType))
        {
            details.Add($"Mime: {image.MimeType.Trim()}");
        }

        if (image.RequiresVisionAnalysis)
        {
            details.Add($"VisionTask: {image.VisionTaskType}");
        }

        sb.Append("> **[Image]**");
        if (details.Count > 0)
        {
            sb.Append(' ').Append(string.Join(" | ", details));
        }

        sb.AppendLine();
        sb.AppendLine();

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
