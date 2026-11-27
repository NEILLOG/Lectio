using System.Diagnostics.CodeAnalysis;

namespace Lectio.Abstractions;

/// <summary>
/// Represents a paragraph or list item text block.
/// </summary>
public sealed record ParagraphBlock : DocumentBlock
{
    /// <summary>
    /// Initializes a new instance of <see cref="ParagraphBlock"/>.
    /// </summary>
    public ParagraphBlock()
    {
    }

    /// <summary>
    /// Initializes a new instance of <see cref="ParagraphBlock"/> with the specified text.
    /// </summary>
    /// <param name="text">Paragraph text content.</param>
    /// <param name="isListItem">Indicates whether this paragraph represents a list item.</param>
    [SetsRequiredMembers]
    public ParagraphBlock(string text, bool isListItem = false)
    {
        ArgumentNullException.ThrowIfNull(text);

        Text = text;
        IsListItem = isListItem;
    }

    /// <summary>
    /// Normalized text content of the paragraph.
    /// </summary>
    public required string Text { get; init; }

    /// <summary>
    /// Indicates whether the paragraph was parsed from a bulleted or numbered list item.
    /// </summary>
    public bool IsListItem { get; init; }
}
