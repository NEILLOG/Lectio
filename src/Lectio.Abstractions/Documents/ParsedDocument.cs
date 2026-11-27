using System.Collections.Frozen;

namespace Lectio.Abstractions;

/// <summary>
/// Unified intermediate representation of a parsed document across all Lectio parser engines.
/// </summary>
public sealed record ParsedDocument
{
    /// <summary>
    /// Original file name (including extension) of the parsed document.
    /// </summary>
    public required string FileName { get; init; }

    /// <summary>
    /// Normalized lowercase file extension including leading dot (e.g. <c>.docx</c>).
    /// </summary>
    public required string FileExtension { get; init; }

    /// <summary>
    /// Logical document category used by downstream chunking and formatting strategies.
    /// </summary>
    public required DocumentKind DocumentKind { get; init; }

    /// <summary>
    /// Document-level metadata extracted by the parser or propagated from <see cref="ParseRequest.Metadata"/>.
    /// </summary>
    public IReadOnlyDictionary<string, string> Metadata { get; init; } = FrozenDictionary<string, string>.Empty;

    /// <summary>
    /// Ordered sections (headings, pages, slides, or worksheets) contained in the document.
    /// </summary>
    public IReadOnlyList<DocumentSection> Sections { get; init; } = [];

    /// <summary>
    /// Non-fatal diagnostics produced during parsing (e.g. evaluation mode, missing fonts, or encrypted sections).
    /// </summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    /// <summary>
    /// Optional identifier or type name of the parser implementation that produced this result.
    /// </summary>
    public string? ParserName { get; init; }
}
