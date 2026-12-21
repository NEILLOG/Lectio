using Lectio.Abstractions;
using Lectio.Chunking.Internal;

namespace Lectio.Chunking;

/// <summary>
/// Default structure-aware <see cref="IDocumentChunker"/> that routes documents by <see cref="DocumentKind"/>
/// to preserve headings, table headers, merged HTML tables, and presentation slides.
/// </summary>
public sealed class StructureAwareChunker : IDocumentChunker
{
    private readonly ITokenCounter _tokenCounter;

    /// <summary>
    /// Initializes a new instance of <see cref="StructureAwareChunker"/>.
    /// </summary>
    /// <param name="tokenCounter">
    /// Optional token counter used to budget and measure chunks; defaults to <see cref="HeuristicTokenCounter"/>.
    /// </param>
    public StructureAwareChunker(ITokenCounter? tokenCounter = null)
    {
        _tokenCounter = tokenCounter ?? new HeuristicTokenCounter();
    }

    /// <inheritdoc />
    public IReadOnlyList<DocumentChunk> Chunk(ParsedDocument document, ChunkOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(document);

        options ??= new ChunkOptions();
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(options.MaxTokens, 0);
        ArgumentOutOfRangeException.ThrowIfNegative(options.OverlapTokens);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(options.SlideMaxTokenMultiplier, 0.0);

        if (document.Sections.Count == 0)
        {
            return [];
        }

        var emitter = new ChunkEmitter(options, _tokenCounter);

        for (int sectionIndex = 0; sectionIndex < document.Sections.Count; sectionIndex++)
        {
            DocumentSection section = document.Sections[sectionIndex];
            emitter.CurrentSectionIndex = sectionIndex;
            switch (document.DocumentKind)
            {
                case DocumentKind.PowerPoint:
                    SlideChunkingStrategy.ProcessSlide(document, section, options, _tokenCounter, emitter);
                    break;

                case DocumentKind.Excel:
                case DocumentKind.Word:
                case DocumentKind.Pdf:
                case DocumentKind.Image:
                case DocumentKind.Text:
                default:
                    ProseChunkingStrategy.ProcessSection(document, section, options, _tokenCounter, emitter);
                    break;
            }
        }

        return emitter.Chunks;
    }
}

internal sealed class ChunkEmitter
{
    private readonly ChunkOptions _options;
    private readonly ITokenCounter _tokenCounter;
    private readonly List<DocumentChunk> _chunks = [];

    public ChunkEmitter(ChunkOptions options, ITokenCounter tokenCounter)
    {
        _options = options;
        _tokenCounter = tokenCounter;
    }

    public IReadOnlyList<DocumentChunk> Chunks => _chunks;

    public int CurrentSectionIndex { get; set; }

    public string? BuildContextHeader(
        ParsedDocument document,
        DocumentSection section,
        IReadOnlyList<string> headingPath,
        string? sheetName)
    {
        if (!_options.IncludeContextHeader)
        {
            return null;
        }

        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(document.FileName))
        {
            parts.Add(document.FileName.Trim());
        }

        if (document.DocumentKind == DocumentKind.PowerPoint)
        {
            if (section.SlideNumber.HasValue)
            {
                parts.Add($"Slide {section.SlideNumber.Value}");
            }

            if (headingPath.Count > 0)
            {
                AddDistinctParts(parts, headingPath);
            }
            else if (!string.IsNullOrWhiteSpace(section.Title))
            {
                AddDistinctPart(parts, section.Title.Trim());
            }
        }
        else if (!string.IsNullOrWhiteSpace(sheetName))
        {
            AddDistinctPart(parts, sheetName.Trim());
            AddDistinctParts(parts, headingPath);
        }
        else if (headingPath.Count > 0)
        {
            AddDistinctParts(parts, headingPath);
        }
        else if (!string.IsNullOrWhiteSpace(section.Title))
        {
            AddDistinctPart(parts, section.Title.Trim());
        }
        else if (section.PageNumber.HasValue)
        {
            parts.Add($"Page {section.PageNumber.Value}");
        }

        return parts.Count == 0 ? null : $"[{string.Join(" > ", parts)}]";
    }

    public int GetBodyBudget(
        ParsedDocument document,
        DocumentSection section,
        IReadOnlyList<string> headingPath,
        string? sheetName)
    {
        string? header = BuildContextHeader(document, section, headingPath, sheetName);
        if (header is null)
        {
            return _options.MaxTokens;
        }

        int headerTokens = _tokenCounter.CountTokens(header + "\n");
        return Math.Max(1, _options.MaxTokens - headerTokens);
    }

    public void Emit(
        ParsedDocument document,
        DocumentSection section,
        IReadOnlyList<string> headingPath,
        string? sheetName,
        int? rowStart,
        int? rowEnd,
        string body)
    {
        string trimmedBody = body.Trim();
        if (trimmedBody.Length == 0)
        {
            return;
        }

        string? contextHeader = BuildContextHeader(document, section, headingPath, sheetName);
        string finalContent = contextHeader is not null
            ? $"{contextHeader}\n{trimmedBody}"
            : trimmedBody;

        int estimatedTokens = _tokenCounter.CountTokens(finalContent);

        _chunks.Add(new DocumentChunk
        {
            Index = _chunks.Count,
            Content = finalContent,
            ContextHeader = contextHeader,
            EstimatedTokens = estimatedTokens,
            Source = new ChunkSourceMetadata
            {
                FileName = document.FileName,
                DocumentKind = document.DocumentKind,
                PageNumber = section.PageNumber,
                SlideNumber = section.SlideNumber,
                SheetName = sheetName,
                RowStart = rowStart,
                RowEnd = rowEnd,
                HeadingPath = headingPath.ToArray(),
                SectionIndex = CurrentSectionIndex,
            },
        });
    }

    private static void AddDistinctParts(List<string> parts, IReadOnlyList<string> additions)
    {
        foreach (string item in additions)
        {
            if (!string.IsNullOrWhiteSpace(item))
            {
                AddDistinctPart(parts, item.Trim());
            }
        }
    }

    private static void AddDistinctPart(List<string> parts, string value)
    {
        if (parts.Count == 0 || !string.Equals(parts[^1], value, StringComparison.Ordinal))
        {
            parts.Add(value);
        }
    }
}
