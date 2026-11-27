using System.Text.Json.Serialization;

namespace Lectio.Abstractions;

/// <summary>
/// Represents the normalized document format category recognized by Lectio parsers.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<DocumentKind>))]
public enum DocumentKind
{
    /// <summary>
    /// Document kind could not be determined.
    /// </summary>
    Unknown = 0,

    /// <summary>
    /// Microsoft Word or rich-text word processing document (e.g. .docx, .doc, .rtf).
    /// </summary>
    Word = 1,

    /// <summary>
    /// Spreadsheet workbook document (e.g. .xlsx, .xls, .xlsm, .ods).
    /// </summary>
    Excel = 2,

    /// <summary>
    /// Presentation slide deck (e.g. .pptx, .ppt).
    /// </summary>
    PowerPoint = 3,

    /// <summary>
    /// Portable Document Format (.pdf).
    /// </summary>
    Pdf = 4,

    /// <summary>
    /// Standalone raster image file (e.g. .png, .jpg, .webp, .tiff, .bmp).
    /// </summary>
    Image = 5,

    /// <summary>
    /// Plain text, Markdown, structured text, CSV, or source code file.
    /// </summary>
    Text = 6,
}
