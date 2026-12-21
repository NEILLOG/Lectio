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
    private const double ParseStartPercent = 0;
    private const double ParseDoneBeforeVisionPercent = 40;
    private const double ParseEndPercent = 90;
    private const double ChunkEndPercent = 100;

    private readonly IReadOnlyList<IDocumentParser> _parsers;
    private readonly IDocumentChunker _chunker;
    private readonly IVisionExtractor? _visionExtractor;
    private readonly ILogger<LectioPipeline> _logger;

    /// <summary>
    /// Initializes a new instance of <see cref="LectioPipeline"/>.
    /// </summary>
    /// <param name="parsers">Registered document parsers evaluated by normalized extension and descending priority.</param>
    /// <param name="chunker">Structure-aware document chunker used while processing documents.</param>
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
    public Task<PipelineResult> ProcessAsync(
        Stream content,
        ParseRequest request,
        PipelineOptions? options = null,
        CancellationToken cancellationToken = default) =>
        ProcessAsync(content, request, options, progress: null, cancellationToken);

    /// <inheritdoc />
    public async Task<PipelineResult> ProcessAsync(
        Stream content,
        ParseRequest request,
        PipelineOptions? options,
        IProgress<PipelineProgress>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        var reporter = new ProgressReporter(progress, _logger, cancellationToken);
        reporter.Report(LectioStage.Parsing, ParseStartPercent);

        ParsedDocument enrichedDocument = await ParseAndEnrichAsync(
            content,
            request,
            options?.EnableVision,
            reporter,
            cancellationToken).ConfigureAwait(false);

        reporter.Report(LectioStage.Parsing, ParseEndPercent);
        reporter.Report(LectioStage.Chunking, ParseEndPercent);

        IReadOnlyList<DocumentChunk> chunks;
        try
        {
            chunks = _chunker.Chunk(enrichedDocument, options?.ChunkOptions);
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or LectioException or ArgumentException or NotSupportedException))
        {
            // Invalid ChunkOptions surface as ArgumentException and stay visible as a caller mistake.
            throw new LectioException(
                LectioErrorCodes.ParseFailed,
                "Chunking the parsed document failed.",
                isTransient: false,
                stage: LectioStage.Chunking,
                innerException: ex);
        }

        reporter.Report(LectioStage.Chunking, ChunkEndPercent, chunks.Count, chunks.Count);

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
            reporter: null,
            cancellationToken);
    }

    private async Task<ParsedDocument> ParseAndEnrichAsync(
        Stream content,
        ParseRequest request,
        bool? enableVisionOverride,
        ProgressReporter? reporter,
        CancellationToken cancellationToken)
    {
        IDocumentParser parser = SelectParser(request.FileName);

        // Caller mistakes are rejected here, so any ArgumentException raised later comes from inside a parser.
        if (!content.CanRead)
        {
            throw new ArgumentException("Input stream must be readable.", nameof(content));
        }

        if (request.MaxFileSizeBytes is <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                request.MaxFileSizeBytes,
                "MaxFileSizeBytes must be positive when specified.");
        }

        ParsedDocument parsed;
        try
        {
            parsed = await parser.ParseAsync(content, request, cancellationToken).ConfigureAwait(false);
        }
        catch (IOException ex) when (ex is not EndOfStreamException)
        {
            // Parsers only read the caller's stream through IO; document damage is reported as LectioException by the parser.
            throw new LectioException(
                LectioErrorCodes.ParseFailed,
                "Reading the input stream failed.",
                isTransient: true,
                stage: LectioStage.Reading,
                innerException: ex);
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or LectioException))
        {
            throw new LectioException(
                LectioErrorCodes.ParseFailed,
                "The document parser failed with an unexpected error.",
                isTransient: false,
                stage: LectioStage.Parsing,
                innerException: ex);
        }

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

        reporter?.Report(LectioStage.Parsing, ParseDoneBeforeVisionPercent);
        return await EnrichWithVisionAsync(parsed, _visionExtractor, reporter, cancellationToken).ConfigureAwait(false);
    }

    private IDocumentParser SelectParser(string fileName)
    {
        string normalizedExtension = NormalizeExtension(Path.GetExtension(fileName));
        if (string.IsNullOrEmpty(normalizedExtension))
        {
            throw new LectioException(
                LectioErrorCodes.UnsupportedFormat,
                "The file name has no extension, so no parser can be selected.",
                isTransient: false,
                stage: LectioStage.Parsing);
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

        throw new LectioException(
            LectioErrorCodes.UnsupportedFormat,
            _parsers.Count == 0
                ? $"No document parsers are registered to handle '{normalizedExtension}'."
                : $"No registered parser supports extension '{normalizedExtension}'.",
            isTransient: false,
            stage: LectioStage.Parsing);
    }

    private async Task<ParsedDocument> EnrichWithVisionAsync(
        ParsedDocument document,
        IVisionExtractor visionExtractor,
        ProgressReporter? reporter,
        CancellationToken cancellationToken)
    {
        if (document.Sections.Count == 0)
        {
            return document;
        }

        int totalVisionTasks = 0;
        foreach (DocumentSection section in document.Sections)
        {
            if (NeedsSectionVision(section))
            {
                totalVisionTasks++;
            }

            foreach (DocumentBlock block in section.Blocks)
            {
                if (block is ImageBlock image && NeedsImageVision(image))
                {
                    totalVisionTasks++;
                }
            }
        }

        var tracker = new VisionTracker(totalVisionTasks, reporter);
        if (totalVisionTasks == 0)
        {
            return document;
        }

        var sectionTasks = new Task<(DocumentSection Section, List<string> Warnings)>[document.Sections.Count];
        for (int i = 0; i < document.Sections.Count; i++)
        {
            sectionTasks[i] = EnrichSectionAsync(document, document.Sections[i], visionExtractor, tracker, cancellationToken);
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

        ParsedDocument enriched = document with
        {
            Sections = updatedSections,
            Warnings = mergedWarnings,
        };

        if (tracker.FailureCount == totalVisionTasks && !HasUsableContent(enriched))
        {
            Exception? last = tracker.LastFailure;
            throw new LectioException(
                LectioErrorCodes.VisionUnavailable,
                "Every vision request failed and the document has no other usable content.",
                isTransient: last is not null && IsTransientVisionFailure(last),
                stage: LectioStage.Parsing,
                innerException: last);
        }

        return enriched;
    }

    private static bool NeedsSectionVision(DocumentSection section) =>
        section.NeedsVisionFallback &&
        section.PageImageProvider is not null &&
        string.IsNullOrWhiteSpace(section.VisionDescription);

    private static bool NeedsImageVision(ImageBlock imageBlock) =>
        imageBlock.RequiresVisionAnalysis &&
        imageBlock.ImageBytesProvider is not null &&
        string.IsNullOrWhiteSpace(imageBlock.VisionDescription);

    private static bool IsTransientVisionFailure(Exception ex) => ex switch
    {
        TimeoutException => true,
        HttpRequestException http => http.StatusCode is null ||
            http.StatusCode == System.Net.HttpStatusCode.TooManyRequests ||
            (int)http.StatusCode >= 500,
        _ => false,
    };

    private static bool HasUsableContent(ParsedDocument document)
    {
        foreach (DocumentSection section in document.Sections)
        {
            if (!string.IsNullOrWhiteSpace(section.VisionDescription) ||
                !string.IsNullOrWhiteSpace(section.SpeakerNotes))
            {
                return true;
            }

            foreach (DocumentBlock block in section.Blocks)
            {
                bool hasText = block switch
                {
                    HeadingBlock heading => !string.IsNullOrWhiteSpace(heading.Text),
                    ParagraphBlock paragraph => !string.IsNullOrWhiteSpace(paragraph.Text),
                    CodeBlock code => !string.IsNullOrWhiteSpace(code.Code),
                    TableBlock table => table.Headers.Any(static h => !string.IsNullOrWhiteSpace(h)) ||
                        table.Rows.Any(static row => row.Any(static cell => !string.IsNullOrWhiteSpace(cell))),
                    ImageBlock image => !string.IsNullOrWhiteSpace(image.VisionDescription),
                    _ => false,
                };

                if (hasText)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private async Task<(DocumentSection Section, List<string> Warnings)> EnrichSectionAsync(
        ParsedDocument document,
        DocumentSection section,
        IVisionExtractor visionExtractor,
        VisionTracker tracker,
        CancellationToken cancellationToken)
    {
        var sectionWarnings = new List<string>();
        DocumentSection currentSection = section;

        Task<(string? Description, List<string> Warnings)>? sectionVisionTask = NeedsSectionVision(section)
            ? ExtractSectionVisionAsync(document, section, visionExtractor, tracker, cancellationToken)
            : null;

        var blockTasks = new List<(int BlockIndex, Task<(ImageBlock Block, List<string> Warnings)> Task)>();
        for (int b = 0; b < section.Blocks.Count; b++)
        {
            if (section.Blocks[b] is ImageBlock imageBlock && NeedsImageVision(imageBlock))
            {
                int capturedIndex = b;
                blockTasks.Add((capturedIndex, ExtractImageVisionAsync(document, section, imageBlock, visionExtractor, tracker, cancellationToken)));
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
        VisionTracker tracker,
        CancellationToken cancellationToken)
    {
        try
        {
            return await ExtractSectionVisionCoreAsync(document, section, visionExtractor, tracker, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            tracker.RecordCompleted();
        }
    }

    private async Task<(string? Description, List<string> Warnings)> ExtractSectionVisionCoreAsync(
        ParsedDocument document,
        DocumentSection section,
        IVisionExtractor visionExtractor,
        VisionTracker tracker,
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
            tracker.RecordFailure(ex);
            warnings.Add($"Vision extraction failed for {label}: {ex.Message}");
            return (null, warnings);
        }
    }

    private async Task<(ImageBlock Block, List<string> Warnings)> ExtractImageVisionAsync(
        ParsedDocument document,
        DocumentSection section,
        ImageBlock imageBlock,
        IVisionExtractor visionExtractor,
        VisionTracker tracker,
        CancellationToken cancellationToken)
    {
        try
        {
            return await ExtractImageVisionCoreAsync(document, section, imageBlock, visionExtractor, tracker, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            tracker.RecordCompleted();
        }
    }

    private async Task<(ImageBlock Block, List<string> Warnings)> ExtractImageVisionCoreAsync(
        ParsedDocument document,
        DocumentSection section,
        ImageBlock imageBlock,
        IVisionExtractor visionExtractor,
        VisionTracker tracker,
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
            tracker.RecordFailure(ex);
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

    private sealed class ProgressReporter(IProgress<PipelineProgress>? progress, ILogger logger, CancellationToken cancellationToken)
    {
        private readonly object _gate = new();
        private double _lastPercent;

        public void Report(LectioStage stage, double percent, int? processed = null, int? total = null)
        {
            if (progress is null)
            {
                return;
            }

            // Reporting inside the lock keeps notifications ordered when concurrent vision tasks complete together.
            lock (_gate)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    return;
                }

                _lastPercent = Math.Max(_lastPercent, Math.Min(100, percent));
                try
                {
                    progress.Report(new PipelineProgress
                    {
                        Stage = stage,
                        Percent = _lastPercent,
                        Processed = processed,
                        Total = total,
                    });
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Progress receiver threw while reporting {Stage}; the exception was ignored.", stage);
                }
            }
        }
    }

    private sealed class VisionTracker(int total, ProgressReporter? reporter)
    {
        private readonly object _gate = new();
        private int _completed;
        private int _failures;
        private Exception? _lastFailure;

        public int FailureCount
        {
            get
            {
                lock (_gate)
                {
                    return _failures;
                }
            }
        }

        public Exception? LastFailure
        {
            get
            {
                lock (_gate)
                {
                    return _lastFailure;
                }
            }
        }

        public void RecordFailure(Exception ex)
        {
            lock (_gate)
            {
                _failures++;
                _lastFailure = ex;
            }
        }

        public void RecordCompleted()
        {
            // Counting and reporting under one lock keeps Processed strictly increasing for the receiver.
            lock (_gate)
            {
                _completed++;
                double percent = ParseDoneBeforeVisionPercent +
                    ((ParseEndPercent - ParseDoneBeforeVisionPercent) * _completed / total);
                reporter?.Report(LectioStage.Parsing, percent, _completed, total);
            }
        }
    }
}
