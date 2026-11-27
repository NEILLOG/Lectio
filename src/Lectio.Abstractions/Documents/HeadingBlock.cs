using System.Diagnostics.CodeAnalysis;

namespace Lectio.Abstractions;

/// <summary>
/// Represents a structural heading block (e.g. H1 through H6).
/// </summary>
public sealed record HeadingBlock : DocumentBlock
{
    /// <summary>
    /// Initializes a new instance of <see cref="HeadingBlock"/>.
    /// </summary>
    public HeadingBlock()
    {
    }

    /// <summary>
    /// Initializes a new instance of <see cref="HeadingBlock"/> with the specified heading level and text.
    /// </summary>
    /// <param name="level">One-based heading depth (e.g. 1 for H1).</param>
    /// <param name="text">Plain heading text.</param>
    [SetsRequiredMembers]
    public HeadingBlock(int level, string text)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(level, 1);
        ArgumentNullException.ThrowIfNull(text);

        Level = level;
        Text = text;
    }

    /// <summary>
    /// One-based heading hierarchy level (e.g. 1 for H1, 2 for H2).
    /// </summary>
    public required int Level { get; init; }

    /// <summary>
    /// Text content of the heading.
    /// </summary>
    public required string Text { get; init; }
}
