using System.Text;

namespace Lectio.Parsers.Text;

/// <summary>
/// Configuration options shared across parsers in <c>Lectio.Parsers.Text</c>.
/// </summary>
public sealed record TextParserOptions
{
    /// <summary>
    /// Default maximum allowed input file size in bytes (50 MB).
    /// </summary>
    public const long DefaultMaxFileSizeBytes = 50L * 1024 * 1024;

    /// <summary>
    /// Maximum allowed input stream size in bytes when <see cref="Lectio.Abstractions.ParseRequest.MaxFileSizeBytes"/>
    /// is not specified. Defaults to 50 MB.
    /// </summary>
    public long MaxFileSizeBytes { get; init; } = DefaultMaxFileSizeBytes;

    /// <summary>
    /// Optional fallback encoding used when automatic charset detection cannot determine an encoding.
    /// Defaults to UTF-8 when <see langword="null"/>.
    /// </summary>
    public Encoding? FallbackEncoding { get; init; }

    /// <summary>
    /// Priority value exposed by the parser's <see cref="Lectio.Abstractions.IDocumentParser.Priority"/> property.
    /// Defaults to <c>100</c>.
    /// </summary>
    public int Priority { get; init; } = 100;
}
