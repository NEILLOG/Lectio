using System.Text;
using Lectio.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol;

namespace Lectio.McpServer;

/// <summary>
/// Pure open-source document parsing, optional VLM enrichment, Markdown rendering, and chunking service
/// for <see cref="LectioLocalMcpTools"/>.
/// </summary>
public sealed class OpenSourceDocumentService
{
    /// <summary>
    /// Minimum allowed <c>maxTokens</c> value for <see cref="ChunkFileAsync"/>.
    /// </summary>
    public const int MinChunkTokens = 64;

    /// <summary>
    /// Maximum allowed <c>maxTokens</c> value for <see cref="ChunkFileAsync"/>.
    /// </summary>
    public const int MaxChunkTokens = 4096;

    /// <summary>
    /// Minimum allowed <c>overlapTokens</c> value for <see cref="ChunkFileAsync"/>.
    /// </summary>
    public const int MinOverlapTokens = 0;

    /// <summary>
    /// Maximum allowed <c>overlapTokens</c> value for <see cref="ChunkFileAsync"/>.
    /// </summary>
    public const int MaxOverlapTokens = 512;

    private readonly IReadOnlyList<IDocumentParser> _parsers;
    private readonly IDocumentChunker _chunker;
    private readonly McpServerCliOptions _options;
    private readonly IVisionExtractor? _visionExtractor;
    private readonly ILogger<OpenSourceDocumentService> _logger;

    /// <summary>
    /// Initializes a new instance of <see cref="OpenSourceDocumentService"/>.
    /// </summary>
    /// <param name="parsers">Registered open-source document parsers.</param>
    /// <param name="chunker">Structure-aware chunker implementation.</param>
    /// <param name="options">Validated CLI and runtime options.</param>
    /// <param name="visionExtractor">Optional VLM extractor when a vision endpoint is configured.</param>
    /// <param name="logger">Optional logger instance.</param>
    public OpenSourceDocumentService(
        IEnumerable<IDocumentParser> parsers,
        IDocumentChunker chunker,
        McpServerCliOptions options,
        IVisionExtractor? visionExtractor = null,
        ILogger<OpenSourceDocumentService>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(parsers);
        ArgumentNullException.ThrowIfNull(chunker);
        ArgumentNullException.ThrowIfNull(options);

        _parsers = parsers.Where(static p => p is not null).ToArray();
        _chunker = chunker;
        _options = options;
        _visionExtractor = visionExtractor;
        _logger = logger ?? NullLogger<OpenSourceDocumentService>.Instance;
    }

    /// <summary>
    /// Parses a local file and renders its content as clean Markdown with optional truncation.
    /// </summary>
    public async Task<ParseDocumentResult> ParseToMarkdownAsync(
        string filePath,
        bool enableVision = false,
        int? maxChars = null,
        CancellationToken cancellationToken = default)
    {
        if (maxChars.HasValue && maxChars.Value <= 0)
        {
            throw new McpException("maxChars parameter must be a positive integer when provided.");
        }

        ParsedDocument document = await ParseFileAsync(filePath, enableVision, cancellationToken).ConfigureAwait(false);
        string markdown = OpenSourceMarkdownRenderer.Render(document);

        bool truncated = false;
        if (maxChars.HasValue && markdown.Length > maxChars.Value)
        {
            markdown = markdown[..maxChars.Value];
            truncated = true;
        }

        return new ParseDocumentResult
        {
            FileName = document.FileName,
            ParserName = document.ParserName,
            DocumentKind = document.DocumentKind,
            SectionCount = document.Sections.Count,
            Warnings = document.Warnings,
            Truncated = truncated,
            Markdown = markdown,
        };
    }

    /// <summary>
    /// Parses a local file and splits it into structure-aware chunks.
    /// </summary>
    public async Task<ChunkDocumentResult> ChunkFileAsync(
        string filePath,
        int maxTokens = 512,
        int overlapTokens = 64,
        bool injectTableHeaders = true,
        bool slideAsSingleChunk = true,
        bool enableVision = false,
        CancellationToken cancellationToken = default)
    {
        int clampedMaxTokens = Math.Clamp(maxTokens, MinChunkTokens, MaxChunkTokens);
        int clampedOverlapTokens = Math.Clamp(overlapTokens, MinOverlapTokens, MaxOverlapTokens);

        ParsedDocument document = await ParseFileAsync(filePath, enableVision, cancellationToken).ConfigureAwait(false);

        var chunkOptions = new ChunkOptions
        {
            MaxTokens = clampedMaxTokens,
            OverlapTokens = clampedOverlapTokens,
            InjectTableHeaders = injectTableHeaders,
            SlideAsSingleChunk = slideAsSingleChunk,
        };

        IReadOnlyList<DocumentChunk> chunks = _chunker.Chunk(document, chunkOptions);
        int totalEstimatedTokens = chunks.Sum(static c => c.EstimatedTokens);

        return new ChunkDocumentResult
        {
            FileName = document.FileName,
            ParserName = document.ParserName,
            ChunkCount = chunks.Count,
            TotalEstimatedTokens = totalEstimatedTokens,
            Warnings = document.Warnings,
            Chunks = chunks,
        };
    }

    /// <summary>
    /// Returns metadata about supported file extensions, parser capabilities, vision status, and allowed directories.
    /// </summary>
    public SupportedFormatsResult GetSupportedFormats()
    {
        var parserInfos = _parsers
            .Select(static p => new ParserDescriptor
            {
                Name = p.GetType().Name,
                Priority = p.Priority,
                SupportedExtensions = p.SupportedExtensions
                    .Select(NormalizeExtension)
                    .Where(static ext => ext.Length > 0)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(static ext => ext, StringComparer.OrdinalIgnoreCase)
                    .ToArray(),
                Capabilities = p.Capabilities,
            })
            .OrderByDescending(static p => p.Priority)
            .ThenBy(static p => p.Name, StringComparer.Ordinal)
            .ToArray();

        string[] supportedExtensions = _parsers
            .SelectMany(static p => p.SupportedExtensions)
            .Select(NormalizeExtension)
            .Where(static ext => ext.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(static ext => ext, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return new SupportedFormatsResult
        {
            Engine = "opensource",
            Version = McpServerCliOptions.ServerVersion,
            SupportedExtensions = supportedExtensions,
            Parsers = parserInfos,
            VisionEnabled = _visionExtractor is not null,
            AllowedDirectories = _options.AllowedDirectories,
            MaxFileSizeMb = _options.MaxFileSizeMb,
        };
    }

    /// <summary>
    /// Validates access and parses the specified file into a <see cref="ParsedDocument"/>.
    /// </summary>
    public async Task<ParsedDocument> ParseFileAsync(
        string filePath,
        bool enableVision = false,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        string fullPath = _options.ValidateAndResolveFilePath(filePath);
        string fileName = Path.GetFileName(fullPath);
        IDocumentParser parser = SelectParserOrThrow(fileName);

        long fileLength = new FileInfo(fullPath).Length;
        if (fileLength > _options.MaxFileSizeBytes)
        {
            throw new McpException(
                $"File '{fileName}' ({fileLength} bytes) exceeds the configured maximum file size of {_options.MaxFileSizeMb} MB ({_options.MaxFileSizeBytes} bytes).");
        }

        var request = new ParseRequest(fileName)
        {
            EnableVision = enableVision,
            MaxFileSizeBytes = _options.MaxFileSizeBytes,
        };

        ParsedDocument parsed;
        try
        {
            await using FileStream stream = File.OpenRead(fullPath);
            parsed = await parser.ParseAsync(stream, request, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (McpException)
        {
            throw;
        }
        catch (LectioException ex)
        {
            throw new McpException($"Failed to parse '{fileName}' ({ex.Code}): {ex.Message}", ex);
        }
        catch (Exception ex)
        {
            throw new McpException($"Failed to parse '{fileName}': {ex.Message}", ex);
        }

        if (!enableVision)
        {
            return parsed;
        }

        return await EnrichWithVisionIfAvailableAsync(parsed, cancellationToken).ConfigureAwait(false);
    }

    private IDocumentParser SelectParserOrThrow(string fileName)
    {
        string normalizedExtension = NormalizeExtension(Path.GetExtension(fileName));
        if (string.IsNullOrEmpty(normalizedExtension))
        {
            throw new McpException(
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

        string available = string.Join(
            ", ",
            _parsers
                .SelectMany(static p => p.SupportedExtensions)
                .Select(NormalizeExtension)
                .Where(static ext => ext.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(static ext => ext, StringComparer.OrdinalIgnoreCase));

        throw new McpException(
            $"Unsupported file extension '{normalizedExtension}' for file '{fileName}'. Supported extensions: {available}.");
    }

    private async Task<ParsedDocument> EnrichWithVisionIfAvailableAsync(
        ParsedDocument parsed,
        CancellationToken cancellationToken)
    {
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
                "Vision enrichment was requested, but no vision endpoint (--vision-url / LECTIO_VISION_ENDPOINT) is configured; skipping vision extraction.";
            _logger.LogWarning(missingExtractorWarning);

            var updatedWarnings = new List<string>(parsed.Warnings.Count + 1);
            updatedWarnings.AddRange(parsed.Warnings);
            updatedWarnings.Add(missingExtractorWarning);
            return parsed with { Warnings = updatedWarnings };
        }

        if (parsed.Sections.Count == 0)
        {
            return parsed;
        }

        var sectionTasks = new Task<(DocumentSection Section, List<string> Warnings)>[parsed.Sections.Count];
        for (int i = 0; i < parsed.Sections.Count; i++)
        {
            sectionTasks[i] = EnrichSectionAsync(parsed, parsed.Sections[i], _visionExtractor, cancellationToken);
        }

        (DocumentSection Section, List<string> Warnings)[] sectionResults =
            await Task.WhenAll(sectionTasks).ConfigureAwait(false);

        var updatedSections = new DocumentSection[sectionResults.Length];
        var mergedWarnings = new List<string>(parsed.Warnings);

        for (int i = 0; i < sectionResults.Length; i++)
        {
            updatedSections[i] = sectionResults[i].Section;
            if (sectionResults[i].Warnings.Count > 0)
            {
                mergedWarnings.AddRange(sectionResults[i].Warnings);
            }
        }

        return parsed with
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

/// <summary>
/// Response payload returned by <c>parse_document</c>.
/// </summary>
public sealed record ParseDocumentResult
{
    /// <summary>
    /// Parsed file name including extension.
    /// </summary>
    public required string FileName { get; init; }

    /// <summary>
    /// Name of the parser that processed the file.
    /// </summary>
    public string? ParserName { get; init; }

    /// <summary>
    /// Normalized document category.
    /// </summary>
    public required DocumentKind DocumentKind { get; init; }

    /// <summary>
    /// Number of extracted sections/pages/slides/sheets.
    /// </summary>
    public required int SectionCount { get; init; }

    /// <summary>
    /// Non-fatal warnings recorded during parsing or vision enrichment.
    /// </summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    /// <summary>
    /// Indicates whether <see cref="Markdown"/> was truncated to fit <c>maxChars</c>.
    /// </summary>
    public required bool Truncated { get; init; }

    /// <summary>
    /// Rendered Markdown output.
    /// </summary>
    public required string Markdown { get; init; }
}

/// <summary>
/// Response payload returned by <c>chunk_document</c>.
/// </summary>
public sealed record ChunkDocumentResult
{
    /// <summary>
    /// Parsed file name including extension.
    /// </summary>
    public required string FileName { get; init; }

    /// <summary>
    /// Name of the parser that processed the file.
    /// </summary>
    public string? ParserName { get; init; }

    /// <summary>
    /// Total number of generated chunks.
    /// </summary>
    public required int ChunkCount { get; init; }

    /// <summary>
    /// Sum of estimated tokens across all emitted chunks.
    /// </summary>
    public required int TotalEstimatedTokens { get; init; }

    /// <summary>
    /// Non-fatal warnings recorded during parsing or vision enrichment.
    /// </summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    /// <summary>
    /// Structure-aware chunks generated from the document.
    /// </summary>
    public IReadOnlyList<DocumentChunk> Chunks { get; init; } = [];
}

/// <summary>
/// Response payload returned by <c>list_supported_formats</c>.
/// </summary>
public sealed record SupportedFormatsResult
{
    /// <summary>
    /// Active engine identifier (<c>opensource</c>).
    /// </summary>
    public required string Engine { get; init; }

    /// <summary>
    /// Server version string.
    /// </summary>
    public required string Version { get; init; }

    /// <summary>
    /// All supported file extensions (normalized lowercase with leading dot).
    /// </summary>
    public IReadOnlyList<string> SupportedExtensions { get; init; } = [];

    /// <summary>
    /// Registered parser descriptors and their capabilities.
    /// </summary>
    public IReadOnlyList<ParserDescriptor> Parsers { get; init; } = [];

    /// <summary>
    /// Indicates whether a VLM vision extractor is configured.
    /// </summary>
    public required bool VisionEnabled { get; init; }

    /// <summary>
    /// Allowed root directories configured via <c>--allowed-dir</c> or <c>LECTIO_MCP_ALLOWED_DIRS</c>.
    /// </summary>
    public IReadOnlyList<string> AllowedDirectories { get; init; } = [];

    /// <summary>
    /// Maximum allowed file size in megabytes.
    /// </summary>
    public required int MaxFileSizeMb { get; init; }
}

/// <summary>
/// Describes a registered open-source parser and its supported extensions and capabilities.
/// </summary>
public sealed record ParserDescriptor
{
    /// <summary>
    /// Parser type name.
    /// </summary>
    public required string Name { get; init; }

    /// <summary>
    /// Selection priority.
    /// </summary>
    public required int Priority { get; init; }

    /// <summary>
    /// Normalized extensions handled by this parser.
    /// </summary>
    public IReadOnlyList<string> SupportedExtensions { get; init; } = [];

    /// <summary>
    /// Capabilities declared by this parser.
    /// </summary>
    public required ParserCapabilities Capabilities { get; init; }
}
