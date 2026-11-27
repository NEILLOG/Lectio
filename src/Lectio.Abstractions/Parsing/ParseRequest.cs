using System.Diagnostics.CodeAnalysis;

namespace Lectio.Abstractions;

/// <summary>
/// Describes an input document parse request passed to <see cref="IDocumentParser"/> or <see cref="ILectioPipeline"/>.
/// </summary>
public sealed record ParseRequest
{
    /// <summary>
    /// Initializes a new instance of <see cref="ParseRequest"/>.
    /// </summary>
    public ParseRequest()
    {
    }

    /// <summary>
    /// Initializes a new instance of <see cref="ParseRequest"/> with the target file name.
    /// </summary>
    /// <param name="fileName">Source file name including extension (used for format detection and provenance).</param>
    [SetsRequiredMembers]
    public ParseRequest(string fileName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);

        FileName = fileName;
    }

    /// <summary>
    /// Source file name including extension (e.g. <c>quarterly-report.xlsx</c>).
    /// </summary>
    public required string FileName { get; init; }

    /// <summary>
    /// Optional MIME content type hint supplied by the caller.
    /// </summary>
    public string? ContentType { get; init; }

    /// <summary>
    /// Indicates whether vision enrichment should be enabled for scanned pages, slides, charts, or images.
    /// </summary>
    public bool EnableVision { get; init; }

    /// <summary>
    /// Optional maximum allowed input stream size in bytes; overrides the parser's configured default limit when set.
    /// </summary>
    public long? MaxFileSizeBytes { get; init; }

    /// <summary>
    /// Optional password for opening encrypted Office or PDF files.
    /// </summary>
    public string? Password { get; init; }

    /// <summary>
    /// Indicates whether spreadsheet parsers should recalculate formulas before reading cell values when supported.
    /// </summary>
    public bool CalculateFormulas { get; init; } = true;

    /// <summary>
    /// Optional caller-supplied metadata pairs to propagate into <see cref="ParsedDocument.Metadata"/>.
    /// </summary>
    public IReadOnlyDictionary<string, string>? Metadata { get; init; }
}
