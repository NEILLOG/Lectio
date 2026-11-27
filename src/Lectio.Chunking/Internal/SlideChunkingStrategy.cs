using System.Text;

using Lectio.Abstractions;

namespace Lectio.Chunking.Internal;

internal static class SlideChunkingStrategy
{
    public static void ProcessSlide(
        ParsedDocument document,
        DocumentSection slide,
        ChunkOptions options,
        ITokenCounter tokenCounter,
        ChunkEmitter emitter)
    {
        string[] headingPath = slide.HeadingPath.ToArray();
        string? slideTitle = string.IsNullOrWhiteSpace(slide.Title) ? null : slide.Title.Trim();

        string unifiedBody = BuildUnifiedSlideBody(slide, slideTitle);
        if (string.IsNullOrWhiteSpace(unifiedBody))
        {
            return;
        }

        if (options.SlideAsSingleChunk)
        {
            string? contextHeader = emitter.BuildContextHeader(document, slide, headingPath, slide.SheetName);
            string fullCandidate = options.IncludeContextHeader && contextHeader is not null
                ? $"{contextHeader}\n{unifiedBody}"
                : unifiedBody;

            int slideBudget = Math.Max(1, (int)Math.Floor(options.MaxTokens * options.SlideMaxTokenMultiplier));
            if (tokenCounter.CountTokens(fullCandidate) <= slideBudget)
            {
                emitter.Emit(
                    document,
                    slide,
                    headingPath,
                    slide.SheetName,
                    rowStart: null,
                    rowEnd: null,
                    unifiedBody);
                return;
            }
        }

        SplitOversizedSlide(document, slide, headingPath, slideTitle, options, tokenCounter, emitter);
    }

    private static string BuildUnifiedSlideBody(DocumentSection slide, string? slideTitle)
    {
        var parts = new List<string>();

        if (slideTitle is not null)
        {
            parts.Add($"# {slideTitle}");
        }

        foreach (var block in slide.Blocks)
        {
            switch (block)
            {
                case HeadingBlock heading:
                    string headingLine = $"{new string('#', Math.Clamp(heading.Level, 1, 6))} {heading.Text.Trim()}";
                    if (slideTitle is null || !string.Equals(heading.Text.Trim(), slideTitle, StringComparison.Ordinal))
                    {
                        parts.Add(headingLine);
                    }

                    break;

                case ParagraphBlock paragraph when !string.IsNullOrWhiteSpace(paragraph.Text):
                    parts.Add(paragraph.Text.Trim());
                    break;

                case CodeBlock code when !string.IsNullOrWhiteSpace(code.Code):
                    string fence = string.IsNullOrWhiteSpace(code.Language) ? "```" : $"```{code.Language.Trim()}";
                    parts.Add($"{fence}\n{code.Code.TrimEnd('\r', '\n')}\n```");
                    break;

                case TableBlock table:
                    string tableText = TableChunker.RenderTableAsSingleText(table);
                    if (!string.IsNullOrWhiteSpace(tableText))
                    {
                        parts.Add(tableText);
                    }

                    break;

                case ImageBlock image:
                    string imageText = ProseChunkingStrategy.FormatImageBlock(image);
                    if (!string.IsNullOrWhiteSpace(imageText))
                    {
                        parts.Add(imageText);
                    }

                    break;
            }
        }

        if (!string.IsNullOrWhiteSpace(slide.VisionDescription))
        {
            parts.Add($"[視覺描述]\n{slide.VisionDescription.Trim()}");
        }

        if (!string.IsNullOrWhiteSpace(slide.SpeakerNotes))
        {
            parts.Add($"[講者備忘稿]\n{slide.SpeakerNotes.Trim()}");
        }

        return string.Join("\n\n", parts);
    }

    private static void SplitOversizedSlide(
        ParsedDocument document,
        DocumentSection slide,
        IReadOnlyList<string> headingPath,
        string? slideTitle,
        ChunkOptions options,
        ITokenCounter tokenCounter,
        ChunkEmitter emitter)
    {
        string titlePrefix = slideTitle is not null ? $"# {slideTitle}\n\n" : string.Empty;
        int titleTokens = titlePrefix.Length > 0 ? tokenCounter.CountTokens(titlePrefix) : 0;
        int baseBodyBudget = emitter.GetBodyBudget(document, slide, headingPath, slide.SheetName);
        int subChunkBudget = Math.Max(1, baseBodyBudget - titleTokens);

        var textBuffer = new List<string>();
        int textBufferTokens = 0;

        void FlushTextBuffer()
        {
            if (textBuffer.Count == 0)
            {
                return;
            }

            string body = titlePrefix + string.Join("\n\n", textBuffer);
            emitter.Emit(
                document,
                slide,
                headingPath,
                slide.SheetName,
                rowStart: null,
                rowEnd: null,
                body);

            textBuffer.Clear();
            textBufferTokens = 0;
        }

        void AppendText(string rawText)
        {
            if (string.IsNullOrWhiteSpace(rawText))
            {
                return;
            }

            var units = TextSplitter.SplitIntoBudgetedUnits(rawText, subChunkBudget, tokenCounter);
            foreach (string unit in units)
            {
                int added = tokenCounter.CountTokens(textBuffer.Count == 0 ? unit : "\n\n" + unit);
                if (textBuffer.Count > 0 && textBufferTokens + added > subChunkBudget)
                {
                    FlushTextBuffer();
                    added = tokenCounter.CountTokens(unit);
                }

                textBuffer.Add(unit);
                textBufferTokens += added;
            }
        }

        foreach (var block in slide.Blocks)
        {
            switch (block)
            {
                case HeadingBlock heading:
                    string trimmedHeading = heading.Text.Trim();
                    if (slideTitle is null || !string.Equals(trimmedHeading, slideTitle, StringComparison.Ordinal))
                    {
                        AppendText($"{new string('#', Math.Clamp(heading.Level, 1, 6))} {trimmedHeading}");
                    }

                    break;

                case ParagraphBlock paragraph:
                    AppendText(paragraph.Text);
                    break;

                case ImageBlock image:
                    string imageText = ProseChunkingStrategy.FormatImageBlock(image);
                    if (!string.IsNullOrWhiteSpace(imageText))
                    {
                        AppendText(imageText);
                    }

                    break;

                case CodeBlock code:
                    FlushTextBuffer();
                    foreach (string codeSlice in TextSplitter.SplitCodeLines(code.Code, code.Language, subChunkBudget, tokenCounter))
                    {
                        emitter.Emit(
                            document,
                            slide,
                            headingPath,
                            slide.SheetName,
                            rowStart: null,
                            rowEnd: null,
                            titlePrefix + codeSlice);
                    }

                    break;

                case TableBlock table:
                    FlushTextBuffer();
                    var tableSlices = TableChunker.SplitTable(table, subChunkBudget, options, tokenCounter);
                    foreach (var slice in tableSlices)
                    {
                        emitter.Emit(
                            document,
                            slide,
                            headingPath,
                            table.SheetName ?? slide.SheetName,
                            slice.RowStart,
                            slice.RowEnd,
                            titlePrefix + slice.Body);
                    }

                    break;
            }
        }

        if (!string.IsNullOrWhiteSpace(slide.VisionDescription))
        {
            AppendText($"[視覺描述]\n{slide.VisionDescription.Trim()}");
        }

        if (!string.IsNullOrWhiteSpace(slide.SpeakerNotes))
        {
            AppendText($"[講者備忘稿]\n{slide.SpeakerNotes.Trim()}");
        }

        FlushTextBuffer();
    }
}
