namespace Lectio.Abstractions;

/// <summary>
/// Represents a tabular data block from Word, Excel, PowerPoint, PDF, or CSV sources.
/// </summary>
public sealed record TableBlock : DocumentBlock
{
    /// <summary>
    /// Column header cell texts extracted for header injection during chunking.
    /// </summary>
    public IReadOnlyList<string> Headers { get; init; } = [];

    /// <summary>
    /// Data rows in row-major order, where each row contains cell text values.
    /// </summary>
    public IReadOnlyList<IReadOnlyList<string>> Rows { get; init; } = [];

    /// <summary>
    /// Indicates whether the source table contains horizontal or vertical merged cells (<c>colspan</c>/<c>rowspan</c>).
    /// </summary>
    public bool HasMergedCells { get; init; }

    /// <summary>
    /// Optional HTML <c>&lt;table&gt;</c> representation preserving merged-cell spans and <c>&lt;thead&gt;</c>.
    /// </summary>
    public string? HtmlRepresentation { get; init; }

    /// <summary>
    /// Optional GitHub-flavored Markdown table representation for simple non-merged tables.
    /// </summary>
    public string? MarkdownRepresentation { get; init; }

    /// <summary>
    /// Worksheet name when the table originates from a spreadsheet.
    /// </summary>
    public string? SheetName { get; init; }

    /// <summary>
    /// Optional one-based starting row index in the source worksheet or table for the first row in <see cref="Rows"/>.
    /// </summary>
    public int? StartRowIndex { get; init; }

    /// <summary>
    /// Optional caption or title associated with the table.
    /// </summary>
    public string? Caption { get; init; }
}
