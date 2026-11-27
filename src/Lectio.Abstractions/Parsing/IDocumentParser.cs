namespace Lectio.Abstractions;

/// <summary>
/// Contract for format-specific document parsers that convert a file stream into a unified <see cref="ParsedDocument"/>.
/// </summary>
public interface IDocumentParser
{
    /// <summary>
    /// Normalized lowercase file extensions supported by this parser, including leading dots (e.g. <c>.docx</c>, <c>.pdf</c>).
    /// </summary>
    IReadOnlyList<string> SupportedExtensions { get; }

    /// <summary>
    /// Parser selection priority when multiple registered parsers handle the same extension; higher values take precedence.
    /// </summary>
    int Priority { get; }

    /// <summary>
    /// Declares optional capabilities (page rendering, chart rendering, legacy formats, formula calculation) supported by this parser.
    /// </summary>
    ParserCapabilities Capabilities { get; }

    /// <summary>
    /// Parses the provided document stream into a structured <see cref="ParsedDocument"/>.
    /// </summary>
    /// <param name="content">Readable stream containing the raw document bytes.</param>
    /// <param name="request">Parse parameters and hints describing the document.</param>
    /// <param name="cancellationToken">Token used to cancel the asynchronous parse operation.</param>
    /// <returns>The unified intermediate representation of the parsed document.</returns>
    Task<ParsedDocument> ParseAsync(
        Stream content,
        ParseRequest request,
        CancellationToken cancellationToken = default);
}
