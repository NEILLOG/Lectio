using System.Diagnostics.CodeAnalysis;

namespace Lectio.Abstractions;

/// <summary>
/// Represents a source code or fenced preformatted code block.
/// </summary>
public sealed record CodeBlock : DocumentBlock
{
    /// <summary>
    /// Initializes a new instance of <see cref="CodeBlock"/>.
    /// </summary>
    public CodeBlock()
    {
    }

    /// <summary>
    /// Initializes a new instance of <see cref="CodeBlock"/> with the specified code content and optional language tag.
    /// </summary>
    /// <param name="code">Source code or preformatted text content.</param>
    /// <param name="language">Optional language identifier (e.g. <c>csharp</c>, <c>sql</c>).</param>
    [SetsRequiredMembers]
    public CodeBlock(string code, string? language = null)
    {
        ArgumentNullException.ThrowIfNull(code);

        Code = code;
        Language = language;
    }

    /// <summary>
    /// Raw code or preformatted text content.
    /// </summary>
    public required string Code { get; init; }

    /// <summary>
    /// Optional programming or markup language tag (e.g. <c>csharp</c>, <c>python</c>, <c>json</c>).
    /// </summary>
    public string? Language { get; init; }
}
