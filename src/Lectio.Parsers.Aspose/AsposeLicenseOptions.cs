namespace Lectio.Parsers.Aspose;

/// <summary>
/// Configuration options for conditional Aspose licensing and custom TrueType/OpenType font directories.
/// </summary>
public sealed class AsposeLicenseOptions
{
    /// <summary>
    /// Optional file path to an <c>Aspose.Total.lic</c> (or component-specific <c>.lic</c>) license file.
    /// When omitted or missing, Aspose runs in Evaluation Mode.
    /// </summary>
    public string? LicensePath { get; set; }

    /// <summary>
    /// Optional factory returning a readable stream containing the Aspose license XML payload.
    /// Takes precedence over <see cref="LicensePath"/> when provided.
    /// </summary>
    public Func<Stream>? LicenseStreamFactory { get; set; }

    /// <summary>
    /// Additional font directories (for example <c>/usr/share/fonts/noto-cjk</c> in Linux Docker containers)
    /// registered across Aspose Words, Cells, Slides, and PDF engines for accurate cross-platform rendering.
    /// </summary>
    public IList<string> FontDirectories { get; set; } = new List<string>();

    /// <summary>
    /// Gets or sets a value indicating whether subdirectories inside <see cref="FontDirectories"/>
    /// should be scanned recursively. Defaults to <see langword="true"/>.
    /// </summary>
    public bool ScanFontSubdirectories { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether an Evaluation Mode warning should be added to
    /// <see cref="Lectio.Abstractions.ParsedDocument.Warnings"/> when running without a valid license.
    /// Defaults to <see langword="true"/>.
    /// </summary>
    public bool IncludeEvaluationModeWarning { get; set; } = true;
}
