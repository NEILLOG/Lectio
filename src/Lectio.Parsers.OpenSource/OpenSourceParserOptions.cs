namespace Lectio.Parsers.OpenSource;

/// <summary>
/// Configuration options shared across open-source Office parsers in <c>Lectio.Parsers.OpenSource</c>.
/// </summary>
public sealed record OpenSourceParserOptions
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
    /// Priority value exposed by the parser's <see cref="Lectio.Abstractions.IDocumentParser.Priority"/> property.
    /// Defaults to <c>100</c>.
    /// </summary>
    public int Priority { get; init; } = 100;
}
