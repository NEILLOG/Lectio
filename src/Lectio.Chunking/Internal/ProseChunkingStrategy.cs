using System.Text;

using Lectio.Abstractions;

namespace Lectio.Chunking.Internal;

internal static class ProseChunkingStrategy
{
    public static void ProcessSection(
        ParsedDocument document,
        DocumentSection section,
        ChunkOptions options,
        ITokenCounter tokenCounter,
        ChunkEmitter emitter)
    {
        var headingStack = new List<string>(section.HeadingPath);
        string? pendingHeadingPrefix = null;
        var proseBuffer = new List<string>();
        int proseBufferTokens = 0;
        var overlapQueue = new List<string>();

        int effectiveOverlap = Math.Min(options.OverlapTokens, Math.Max(0, options.MaxTokens - 1));

        void FlushProseBuffer(bool resetOverlap)
        {
            if (proseBuffer.Count == 0)
            {
                if (resetOverlap)
                {
                    overlapQueue.Clear();
                }

                return;
            }

            string body = string.Join("\n\n", proseBuffer);
            emitter.Emit(
                document,
                section,
                headingStack.ToArray(),
                section.SheetName,
                rowStart: null,
                rowEnd: null,
                body);

            if (resetOverlap || effectiveOverlap == 0)
            {
                overlapQueue.Clear();
            }
            else
            {
                overlapQueue = BuildOverlapTail(proseBuffer, effectiveOverlap, tokenCounter);
            }

            proseBuffer.Clear();
            proseBufferTokens = 0;
        }

        void AppendProseText(string rawText)
        {
            if (string.IsNullOrWhiteSpace(rawText))
            {
                return;
            }

            string[] headingSnapshot = headingStack.ToArray();
            int bodyBudget = emitter.GetBodyBudget(document, section, headingSnapshot, section.SheetName);

            // Split rawText only if a paragraph/section itself exceeds bodyBudget.
            var units = TextSplitter.SplitIntoBudgetedUnits(rawText, bodyBudget, tokenCounter);
            foreach (string unit in units)
            {
                // Prepend pending heading text on the first unit of a new heading section.
                string unitWithHeading = pendingHeadingPrefix is not null
                    ? $"{pendingHeadingPrefix}\n\n{unit}"
                    : unit;

                if (pendingHeadingPrefix is not null && tokenCounter.CountTokens(unitWithHeading) <= bodyBudget)
                {
                    pendingHeadingPrefix = null;
                    AddUnitWithOverlap(unitWithHeading, bodyBudget);
                }
                else
                {
                    if (pendingHeadingPrefix is not null)
                    {
                        AddUnitWithOverlap(pendingHeadingPrefix, bodyBudget);
                        pendingHeadingPrefix = null;
                    }

                    AddUnitWithOverlap(unit, bodyBudget);
                }
            }
        }

        void AddUnitWithOverlap(string unit, int bodyBudget)
        {
            int addedTokens = tokenCounter.CountTokens(proseBuffer.Count == 0 ? unit : "\n\n" + unit);
            if (proseBuffer.Count > 0 && proseBufferTokens + addedTokens > bodyBudget)
            {
                FlushProseBuffer(resetOverlap: false);
            }

            if (proseBuffer.Count == 0 && overlapQueue.Count > 0)
            {
                int overlapTokens = tokenCounter.CountTokens(string.Join("\n\n", overlapQueue));
                int unitTokens = tokenCounter.CountTokens(unit);
                if (unitTokens + overlapTokens + 1 > bodyBudget)
                {
                    var sentences = TextSplitter.SplitSentences(unit);
                    if (sentences.Count > 1)
                    {
                        foreach (string sentence in sentences)
                        {
                            AddUnitWithOverlap(sentence, bodyBudget);
                        }

                        return;
                    }
                }

                int availableForOverlap = Math.Max(0, bodyBudget - unitTokens - 1);
                var fitOverlap = FitOverlapUnits(overlapQueue, availableForOverlap, tokenCounter);
                if (fitOverlap.Count > 0)
                {
                    proseBuffer.AddRange(fitOverlap);
                    proseBufferTokens = tokenCounter.CountTokens(string.Join("\n\n", proseBuffer));
                }
            }

            int finalAddedTokens = tokenCounter.CountTokens(proseBuffer.Count == 0 ? unit : "\n\n" + unit);
            proseBuffer.Add(unit);
            proseBufferTokens += finalAddedTokens;
        }

        foreach (var block in section.Blocks)
        {
            switch (block)
            {
                case HeadingBlock heading:
                    FlushProseBuffer(resetOverlap: true);
                    pendingHeadingPrefix = null;
                    UpdateHeadingStack(headingStack, heading);
                    pendingHeadingPrefix = $"{new string('#', Math.Clamp(heading.Level, 1, 6))} {heading.Text.Trim()}";
                    break;

                case ParagraphBlock paragraph:
                    AppendProseText(paragraph.Text);
                    break;

                case ImageBlock image:
                    string imageText = FormatImageBlock(image);
                    if (!string.IsNullOrWhiteSpace(imageText))
                    {
                        AppendProseText(imageText);
                    }

                    break;

                case CodeBlock code:
                    FlushProseBuffer(resetOverlap: true);
                    string[] codeHeadingSnapshot = headingStack.ToArray();
                    int codeBudget = emitter.GetBodyBudget(document, section, codeHeadingSnapshot, section.SheetName);
                    string codeToEmit = code.Code;
                    var codeChunks = TextSplitter.SplitCodeLines(codeToEmit, code.Language, codeBudget, tokenCounter);
                    for (int i = 0; i < codeChunks.Count; i++)
                    {
                        string chunkBody = i == 0 && pendingHeadingPrefix is not null
                            ? $"{pendingHeadingPrefix}\n\n{codeChunks[i]}"
                            : codeChunks[i];
                        pendingHeadingPrefix = null;
                        emitter.Emit(
                            document,
                            section,
                            codeHeadingSnapshot,
                            section.SheetName,
                            rowStart: null,
                            rowEnd: null,
                            chunkBody);
                    }

                    break;

                case TableBlock table:
                    FlushProseBuffer(resetOverlap: true);
                    string[] tableHeadingSnapshot = headingStack.ToArray();
                    string? effectiveSheetName = table.SheetName ?? section.SheetName;
                    int tableBudget = emitter.GetBodyBudget(document, section, tableHeadingSnapshot, effectiveSheetName);
                    var tableSlices = TableChunker.SplitTable(table, tableBudget, options, tokenCounter);
                    for (int i = 0; i < tableSlices.Count; i++)
                    {
                        var slice = tableSlices[i];
                        string sliceBody = i == 0 && pendingHeadingPrefix is not null
                            ? $"{pendingHeadingPrefix}\n\n{slice.Body}"
                            : slice.Body;
                        pendingHeadingPrefix = null;
                        emitter.Emit(
                            document,
                            section,
                            tableHeadingSnapshot,
                            effectiveSheetName,
                            slice.RowStart,
                            slice.RowEnd,
                            sliceBody);
                    }

                    break;
            }
        }

        if (!string.IsNullOrWhiteSpace(section.VisionDescription))
        {
            AppendProseText(section.VisionDescription);
        }

        // Flush any remaining prose, or emit standalone heading if a section only contained a heading.
        if (proseBuffer.Count > 0)
        {
            FlushProseBuffer(resetOverlap: true);
        }
        else if (pendingHeadingPrefix is not null)
        {
            emitter.Emit(
                document,
                section,
                headingStack.ToArray(),
                section.SheetName,
                rowStart: null,
                rowEnd: null,
                pendingHeadingPrefix);
        }
    }

    public static string FormatImageBlock(ImageBlock image)
    {
        var sb = new StringBuilder();
        string? label = !string.IsNullOrWhiteSpace(image.Caption)
            ? image.Caption.Trim()
            : (!string.IsNullOrWhiteSpace(image.AltText) ? image.AltText.Trim() : null);

        if (!string.IsNullOrWhiteSpace(image.VisionDescription))
        {
            if (label is not null)
            {
                sb.Append("[圖片: ").Append(label).Append("]\n");
            }

            sb.Append(image.VisionDescription.Trim());
        }
        else if (label is not null)
        {
            sb.Append("[圖片: ").Append(label).Append(']');
        }

        return sb.ToString();
    }

    private static void UpdateHeadingStack(List<string> stack, HeadingBlock heading)
    {
        int targetParentCount = Math.Max(0, heading.Level - 1);
        if (stack.Count > targetParentCount)
        {
            stack.RemoveRange(targetParentCount, stack.Count - targetParentCount);
        }

        string trimmed = heading.Text.Trim();
        if (trimmed.Length > 0)
        {
            stack.Add(trimmed);
        }
    }

    private static List<string> BuildOverlapTail(
        IReadOnlyList<string> chunkUnits,
        int overlapBudget,
        ITokenCounter tokenCounter)
    {
        if (overlapBudget <= 0 || chunkUnits.Count == 0)
        {
            return [];
        }

        // Collect sentence-level candidates from the end of the chunk so overlap respects sentence boundaries.
        var candidates = new List<string>();
        for (int i = chunkUnits.Count - 1; i >= 0; i--)
        {
            string unit = chunkUnits[i];
            int unitTokens = tokenCounter.CountTokens(unit);
            if (unitTokens <= overlapBudget)
            {
                candidates.Add(unit);
            }
            else
            {
                var sentences = TextSplitter.SplitSentences(unit);
                for (int s = sentences.Count - 1; s >= 0; s--)
                {
                    candidates.Add(sentences[s]);
                }

                break;
            }
        }

        var selected = new List<string>();
        int usedTokens = 0;

        foreach (string candidate in candidates)
        {
            int added = tokenCounter.CountTokens(selected.Count == 0 ? candidate : candidate + "\n\n");
            if (usedTokens + added > overlapBudget)
            {
                break;
            }

            selected.Add(candidate);
            usedTokens += added;
        }

        selected.Reverse();
        return selected;
    }

    private static List<string> FitOverlapUnits(
        IReadOnlyList<string> overlapQueue,
        int maxOverlapTokens,
        ITokenCounter tokenCounter)
    {
        if (maxOverlapTokens <= 0 || overlapQueue.Count == 0)
        {
            return [];
        }

        var fit = new List<string>();
        int usedTokens = 0;

        for (int i = overlapQueue.Count - 1; i >= 0; i--)
        {
            string item = overlapQueue[i];
            int added = tokenCounter.CountTokens(fit.Count == 0 ? item : item + "\n\n");
            if (usedTokens + added > maxOverlapTokens)
            {
                break;
            }

            fit.Add(item);
            usedTokens += added;
        }

        fit.Reverse();
        return fit;
    }
}
