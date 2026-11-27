using System.Text;
using Lectio.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Lectio.Extensions.DI;

/// <summary>
/// Default <see cref="ILectioPipeline"/> implementation that selects the highest-priority
/// <see cref="IDocumentParser"/> matching the requested file extension, optionally enriches scanned pages,
/// slides, charts, and images via <see cref="IVisionExtractor"/>, and segments the document via <see cref="IDocumentChunker"/>.
/// </summary>
public sealed class LectioPipeline : ILectioPipeline
{
    private readonly IReadOnlyList<IDocumentParser> _parsers;
    private readonly IDocumentChunker _chunker;
    private readonly IVisionExtractor? _visionExtractor;
    private readonly ILogger<LectioPipeline> _logger;

    /// <summary>
    /// Initializes a new instance of <see cref="LectioPipeline"/>.
    /// </summary>
    /// <param name="parsers">Registered document parsers evaluated by normalized extension and descending priority.</param>
    /// <param name="chunker">Structure-aware document chunker used by <see cref="ProcessAsync"/>.</param>
    /// <param name="visionExtractor">Optional vision extractor invoked when vision enrichment is enabled.</param>
    /// <param name="logger">Optional logger instance.</param>
    public LectioPipeline(
        IEnumerable<IDocumentParser> parsers,
        IDocumentChunker chunker,
        IVisionExtractor? visionExtractor = null,
        ILogger<LectioPipeline>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(parsers);
        ArgumentNullException.ThrowIfNull(chunker);

        _parsers = parsers.Where(static p => p is not null).ToArray();
        _chunker = chunker;
        _visionExtractor = visionExtractor;
        _logger = logger ?? NullLogger<LectioPipeline>.Instance;
    }

    /// <inheritdoc />
    public async Task<PipelineResult> ProcessAsync(
        Stream content,
        ParseRequest request,
        PipelineOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        ParsedDocument enrichedDocument = await ParseAndEnrichAsync(
            content,
            request,
            options?.EnableVision,
            cancellationToken).ConfigureAwait(false);

        IReadOnlyList<DocumentChunk> chunks = _chunker.Chunk(enrichedDocument, options?.ChunkOptions);

        return new PipelineResult
        {
            Document = enrichedDocument,
            Chunks = chunks,
        };
    }

    /// <inheritdoc />
    public Task<ParsedDocument> ParseOnlyAsync(
        Stream content,
        ParseRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        return ParseAndEnrichAsync(
            content,
            request,
            enableVisionOverride: null,
            cancellationToken);
    }

    private async Task<ParsedDocument> ParseAndEnrichAsync(
        Stream content,
        ParseRequest request,
        bool? enableVisionOverride,
        CancellationToken cancellationToken)
    {
        IDocumentParser parser = SelectParser(request.FileName);
        ParsedDocument parsed = await parser.ParseAsync(content, request, cancellationToken).ConfigureAwait(false);

        bool enableVision = enableVisionOverride ?? request.EnableVision;
        if (!enableVision)
        {
            return parsed;
        }

        if (_visionExtractor is null)
        {
            bool hasVisionCandidates = parsed.Sections.Any(static section =>
                (section.NeedsVisionFallback && section.PageImageProvider is not null) ||
                section.Blocks.OfType<ImageBlock>().Any(static img => img.RequiresVisionAnalysis && img.ImageBytesProvider is not null));

            if (!hasVisionCandidates)
            {
                return parsed;
            }

            const string missingExtractorWarning =
                "Vision enrichment was enabled, but no IVisionExtractor is registered in the service container; skipping vision extraction.";
            _logger.LogWarning(missingExtractorWarning);

            var warningsWithMissingExtractor = new List<string>(parsed.Warnings.Count + 1);
            warningsWithMissingExtractor.AddRange(parsed.Warnings);
            warningsWithMissingExtractor.Add(missingExtractorWarning);
            return parsed with { Warnings = warningsWithMissingExtractor };
        }

        return await EnrichWithVisionAsync(parsed, _visionExtractor, cancellationToken).ConfigureAwait(false);
    }

    private IDocumentParser SelectParser(string fileName)
    {
        string normalizedExtension = NormalizeExtension(Path.GetExtension(fileName));
        if (string.IsNullOrEmpty(normalizedExtension))
        {
            throw new NotSupportedException(
                $"Cannot determine a supported file extension from file name '{fileName}'.");
        }

        IDocumentParser? selected = null;
        int bestPriority = int.MinValue;

        for (int i = 0; i < _parsers.Count; i++)
        {
            IDocumentParser candidate = _parsers[i];
            if (!SupportsExtension(candidate, normalizedExtension))
            {
                continue;
            }

            // Use >= so later-registered parsers win ties deterministically.
            if (selected is null || candidate.Priority >= bestPriority)
            {
                selected = candidate;
                bestPriority = candidate.Priority;
            }
        }

        if (selected is not null)
        {
            return selected;
        }

        string availableExtensions = string.Join(
            ", ",
            _parsers
                .SelectMany(static p => p.SupportedExtensions)
                .Select(NormalizeExtension)
                .Where(static ext => !string.IsNullOrEmpty(ext))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(static ext => ext, StringComparer.OrdinalIgnoreCase));

        throw new NotSupportedException(
            availableExtensions.Length == 0
                ? $"No document parsers are registered to handle '{normalizedExtension}' (file '{fileName}')."
                : $"No registered parser supports extension '{normalizedExtension}' (file '{fileName}'). Supported extensions: {availableExtensions}.");
    }

    private async Task<ParsedDocument> EnrichWithVisionAsync(
        ParsedDocument document,
        IVisionExtractor visionExtractor,
        CancellationToken cancellationToken)
    {
        if (document.Sections.Count == 0)
        {
            return document;
        }

        var sectionTasks = new Task<(DocumentSection Section, List<string> Warnings)>[document.Sections.Count];
        for (int i = 0; i < document.Sections.Count; i++)
        {
            sectionTasks[i] = EnrichSectionAsync(document, document.Sections[i], visionExtractor, cancellationToken);
        }

        (DocumentSection Section, List<string> Warnings)[] sectionResults =
            await Task.WhenAll(sectionTasks).ConfigureAwait(false);

        var updatedSections = new DocumentSection[sectionResults.Length];
        var mergedWarnings = new List<string>(document.Warnings);

        for (int i = 0; i < sectionResults.Length; i++)
        {
            updatedSections[i] = sectionResults[i].Section;
            if (sectionResults[i].Warnings.Count > 0)
            {
                mergedWarnings.AddRange(sectionResults[i].Warnings);
            }
        }

        return document with
        {
            Sections = updatedSections,
            Warnings = mergedWarnings,
        };
    }

    private async Task<(DocumentSection Section, List<string> Warnings)> EnrichSectionAsync(
        ParsedDocument document,
        DocumentSection section,
        IVisionExtractor visionExtractor,
        CancellationToken cancellationToken)
    {
        var sectionWarnings = new List<string>();
        DocumentSection currentSection = section;

        bool shouldEnrichSection =
            section.NeedsVisionFallback &&
            section.PageImageProvider is not null &&
            string.IsNullOrWhiteSpace(section.VisionDescription);

        Task<(string? Description, List<string> Warnings)>? sectionVisionTask = shouldEnrichSection
            ? ExtractSectionVisionAsync(document, section, visionExtractor, cancellationToken)
            : null;

        var blockTasks = new List<(int BlockIndex, Task<(ImageBlock Block, List<string> Warnings)> Task)>();
        for (int b = 0; b < section.Blocks.Count; b++)
        {
            if (section.Blocks[b] is ImageBlock imageBlock &&
                imageBlock.RequiresVisionAnalysis &&
                imageBlock.ImageBytesProvider is not null &&
                string.IsNullOrWhiteSpace(imageBlock.VisionDescription))
            {
                int capturedIndex = b;
                blockTasks.Add((capturedIndex, ExtractImageVisionAsync(document, section, imageBlock, visionExtractor, cancellationToken)));
            }
        }

        if (sectionVisionTask is not null)
        {
            (string? description, List<string> warnings) = await sectionVisionTask.ConfigureAwait(false);
            sectionWarnings.AddRange(warnings);
            if (!string.IsNullOrWhiteSpace(description))
            {
                currentSection = currentSection with { VisionDescription = description };
            }
        }

        if (blockTasks.Count > 0)
        {
            await Task.WhenAll(blockTasks.Select(static x => x.Task)).ConfigureAwait(false);

            var updatedBlocks = currentSection.Blocks.ToArray();
            foreach ((int blockIndex, Task<(ImageBlock Block, List<string> Warnings)> task) in blockTasks)
            {
                (ImageBlock updatedImage, List<string> imageWarnings) = await task.ConfigureAwait(false);
                updatedBlocks[blockIndex] = updatedImage;
                sectionWarnings.AddRange(imageWarnings);
            }

            currentSection = currentSection with { Blocks = updatedBlocks };
        }

        return (currentSection, sectionWarnings);
    }

    private async Task<(string? Description, List<string> Warnings)> ExtractSectionVisionAsync(
        ParsedDocument document,
        DocumentSection section,
        IVisionExtractor visionExtractor,
        CancellationToken cancellationToken)
    {
        var warnings = new List<string>();
        string label = DescribeSectionLocation(section);

        try
        {
            ReadOnlyMemory<byte> imageBytes = await section.PageImageProvider!(cancellationToken).ConfigureAwait(false);
            if (imageBytes.IsEmpty)
            {
                warnings.Add($"Skipped vision enrichment for {label}: rendered page/slide image was empty.");
                return (null, warnings);
            }

            VisionTaskType taskType = section.VisionTaskType ??
                (document.DocumentKind == DocumentKind.PowerPoint
                    ? VisionTaskType.SlideDiagramDescribe
                    : VisionTaskType.PdfPageToMarkdown);

            var context = new VisionContext
            {
                FileName = document.FileName,
                MimeType = section.PageImageMimeType,
                PageNumber = section.PageNumber,
                SlideNumber = section.SlideNumber,
                SheetName = section.SheetName,
                SurroundingText = BuildSectionSurroundingText(section),
                HeadingPath = section.HeadingPath.Count > 0 ? section.HeadingPath : null,
            };

            VisionResult result = await visionExtractor
                .ExtractAsync(imageBytes, taskType, context, cancellationToken)
                .ConfigureAwait(false);

            if (result.Warnings.Count > 0)
            {
                warnings.AddRange(result.Warnings);
            }

            return (result.Content, warnings);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Vision extraction failed for {Location} in '{FileName}'.", label, document.FileName);
            warnings.Add($"Vision extraction failed for {label}: {ex.Message}");
            return (null, warnings);
        }
    }

    private async Task<(ImageBlock Block, List<string> Warnings)> ExtractImageVisionAsync(
        ParsedDocument document,
        DocumentSection section,
        ImageBlock imageBlock,
        IVisionExtractor visionExtractor,
        CancellationToken cancellationToken)
    {
        var warnings = new List<string>();
        string label = DescribeImageLocation(section, imageBlock);

        try
        {
            ReadOnlyMemory<byte> imageBytes = await imageBlock.ImageBytesProvider!(cancellationToken).ConfigureAwait(false);
            if (imageBytes.IsEmpty)
            {
                warnings.Add($"Skipped vision enrichment for {label}: image byte payload was empty.");
                return (imageBlock, warnings);
            }

            var context = new VisionContext
            {
                FileName = document.FileName,
                MimeType = imageBlock.MimeType,
                PageNumber = section.PageNumber,
                SlideNumber = section.SlideNumber,
                SheetName = section.SheetName,
                SurroundingText = BuildImageSurroundingText(imageBlock, section),
                HeadingPath = section.HeadingPath.Count > 0 ? section.HeadingPath : null,
            };

            VisionResult result = await visionExtractor
                .ExtractAsync(imageBytes, imageBlock.VisionTaskType, context, cancellationToken)
                .ConfigureAwait(false);

            if (result.Warnings.Count > 0)
            {
                warnings.AddRange(result.Warnings);
            }

            ImageBlock updated = string.IsNullOrWhiteSpace(result.Content)
                ? imageBlock
                : imageBlock with { VisionDescription = result.Content };

            return (updated, warnings);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Vision extraction failed for {Location} in '{FileName}'.", label, document.FileName);
            warnings.Add($"Vision extraction failed for {label}: {ex.Message}");
            return (imageBlock, warnings);
        }
    }

    private static bool SupportsExtension(IDocumentParser parser, string normalizedExtension)
    {
        foreach (string supported in parser.SupportedExtensions)
        {
            if (string.Equals(NormalizeExtension(supported), normalizedExtension, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static string NormalizeExtension(string? extension)
    {
        if (string.IsNullOrWhiteSpace(extension))
        {
            return string.Empty;
        }

        string trimmed = extension.Trim().ToLowerInvariant();
        return trimmed.StartsWith('.') ? trimmed : "." + trimmed;
    }

    private static string DescribeSectionLocation(DocumentSection section)
    {
        if (section.PageNumber.HasValue)
        {
            return $"page {section.PageNumber.Value}";
        }

        if (section.SlideNumber.HasValue)
        {
            return $"slide {section.SlideNumber.Value}";
        }

        if (!string.IsNullOrWhiteSpace(section.SheetName))
        {
            return $"sheet '{section.SheetName}'";
        }

        return !string.IsNullOrWhiteSpace(section.Title)
            ? $"section '{section.Title}'"
            : "section";
    }

    private static string DescribeImageLocation(DocumentSection section, ImageBlock imageBlock)
    {
        string? imageName = !string.IsNullOrWhiteSpace(imageBlock.Caption)
            ? imageBlock.Caption
            : imageBlock.AltText;

        string sectionLabel = DescribeSectionLocation(section);
        return string.IsNullOrWhiteSpace(imageName)
            ? $"image in {sectionLabel}"
            : $"image '{imageName}' in {sectionLabel}";
    }

    private static string? BuildSectionSurroundingText(DocumentSection section)
    {
        var sb = new StringBuilder();

        if (!string.IsNullOrWhiteSpace(section.Title))
        {
            sb.AppendLine(section.Title.Trim());
        }

        foreach (DocumentBlock block in section.Blocks)
        {
            switch (block)
            {
                case HeadingBlock heading when !string.IsNullOrWhiteSpace(heading.Text):
                    sb.AppendLine(heading.Text.Trim());
                    break;
                case ParagraphBlock paragraph when !string.IsNullOrWhiteSpace(paragraph.Text):
                    sb.AppendLine(paragraph.Text.Trim());
                    break;
            }

            if (sb.Length >= 1000)
            {
                break;
            }
        }

        if (!string.IsNullOrWhiteSpace(section.SpeakerNotes))
        {
            sb.Append("Speaker notes: ").AppendLine(section.SpeakerNotes.Trim());
        }

        string text = sb.ToString().Trim();
        if (text.Length == 0)
        {
            return null;
        }

        return text.Length <= 1200 ? text : text[..1200];
    }

    private static string? BuildImageSurroundingText(ImageBlock imageBlock, DocumentSection section)
    {
        var parts = new List<string>(3);

        if (!string.IsNullOrWhiteSpace(imageBlock.Caption))
        {
            parts.Add($"Caption: {imageBlock.Caption.Trim()}");
        }

        if (!string.IsNullOrWhiteSpace(imageBlock.AltText))
        {
            parts.Add($"Alt text: {imageBlock.AltText.Trim()}");
        }

        if (!string.IsNullOrWhiteSpace(section.Title))
        {
            parts.Add($"Section: {section.Title.Trim()}");
        }

        return parts.Count == 0 ? null : string.Join("\n", parts);
    }
}
