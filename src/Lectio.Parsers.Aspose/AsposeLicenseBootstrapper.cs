namespace Lectio.Parsers.Aspose;

/// <summary>
/// Thread-safe one-time initializer for conditional <c>Aspose.Total</c> licensing (Words, Cells, Slides, PDF)
/// and cross-platform custom font directory registration.
/// </summary>
public sealed class AsposeLicenseBootstrapper
{
    private static readonly Lock GlobalAsposeLock = new();
    private readonly Lock _instanceLock = new();

    private bool _initialized;
    private bool _isWordsLicensed;
    private bool _isCellsLicensed;
    private bool _isSlidesLicensed;
    private bool _isPdfLicensed;
    private IReadOnlyList<string> _initializationWarnings = [];

    /// <summary>
    /// Initializes a new instance of <see cref="AsposeLicenseBootstrapper"/> with optional license and font configuration.
    /// </summary>
    /// <param name="options">Optional licensing and font directory configuration.</param>
    public AsposeLicenseBootstrapper(AsposeLicenseOptions? options = null)
    {
        Options = options ?? new AsposeLicenseOptions();
    }

    /// <summary>
    /// Gets the configuration options associated with this bootstrapper.
    /// </summary>
    public AsposeLicenseOptions Options { get; }

    /// <summary>
    /// Gets a value indicating whether <see cref="EnsureInitialized"/> has completed.
    /// </summary>
    public bool IsInitialized
    {
        get
        {
            lock (_instanceLock)
            {
                return _initialized;
            }
        }
    }

    /// <summary>
    /// Gets a value indicating whether all four Aspose components (Words, Cells, Slides, PDF)
    /// were successfully licensed.
    /// </summary>
    public bool IsLicensed
    {
        get
        {
            lock (_instanceLock)
            {
                return _isWordsLicensed && _isCellsLicensed && _isSlidesLicensed && _isPdfLicensed;
            }
        }
    }

    /// <summary>
    /// Gets a value indicating whether Aspose is operating in Evaluation Mode (one or more components unlicensed).
    /// </summary>
    public bool IsEvaluationMode => !IsLicensed;

    /// <summary>
    /// Gets a value indicating whether <c>Aspose.Words</c> has an active license applied by this bootstrapper.
    /// </summary>
    public bool IsWordsLicensed
    {
        get
        {
            lock (_instanceLock)
            {
                return _isWordsLicensed;
            }
        }
    }

    /// <summary>
    /// Gets a value indicating whether <c>Aspose.Cells</c> has an active license applied by this bootstrapper.
    /// </summary>
    public bool IsCellsLicensed
    {
        get
        {
            lock (_instanceLock)
            {
                return _isCellsLicensed;
            }
        }
    }

    /// <summary>
    /// Gets a value indicating whether <c>Aspose.Slides</c> has an active license applied by this bootstrapper.
    /// </summary>
    public bool IsSlidesLicensed
    {
        get
        {
            lock (_instanceLock)
            {
                return _isSlidesLicensed;
            }
        }
    }

    /// <summary>
    /// Gets a value indicating whether <c>Aspose.PDF</c> has an active license applied by this bootstrapper.
    /// </summary>
    public bool IsPdfLicensed
    {
        get
        {
            lock (_instanceLock)
            {
                return _isPdfLicensed;
            }
        }
    }

    /// <summary>
    /// Gets non-fatal diagnostic warnings recorded during license loading or font directory registration.
    /// </summary>
    public IReadOnlyList<string> InitializationWarnings
    {
        get
        {
            lock (_instanceLock)
            {
                return _initializationWarnings;
            }
        }
    }

    /// <summary>
    /// Performs thread-safe, idempotent one-time initialization of Aspose licenses and custom font directories.
    /// Subsequent calls return immediately without re-applying licenses.
    /// </summary>
    public void EnsureInitialized()
    {
        lock (_instanceLock)
        {
            if (_initialized)
            {
                return;
            }

            var warnings = new List<string>();

            lock (GlobalAsposeLock)
            {
                ApplyLicenses(warnings);
                ApplyFontDirectories(warnings);
            }

            _initializationWarnings = warnings.ToArray();
            _initialized = true;
        }
    }

    private void ApplyLicenses(List<string> warnings)
    {
        byte[]? licenseBytes = TryReadLicenseBytes(warnings);
        if (licenseBytes is null)
        {
            return;
        }

        _isWordsLicensed = TryApplyComponentLicense(
            "Aspose.Words",
            () =>
            {
                using var stream = new MemoryStream(licenseBytes, writable: false);
                new global::Aspose.Words.License().SetLicense(stream);
            },
            warnings);

        _isCellsLicensed = TryApplyComponentLicense(
            "Aspose.Cells",
            () =>
            {
                using var stream = new MemoryStream(licenseBytes, writable: false);
                new global::Aspose.Cells.License().SetLicense(stream);
            },
            warnings);

        _isSlidesLicensed = TryApplyComponentLicense(
            "Aspose.Slides",
            () =>
            {
                using var stream = new MemoryStream(licenseBytes, writable: false);
                new global::Aspose.Slides.License().SetLicense(stream);
            },
            warnings);

        _isPdfLicensed = TryApplyComponentLicense(
            "Aspose.PDF",
            () =>
            {
                using var stream = new MemoryStream(licenseBytes, writable: false);
                new global::Aspose.Pdf.License().SetLicense(stream);
            },
            warnings);
    }

    private byte[]? TryReadLicenseBytes(List<string> warnings)
    {
        if (Options.LicenseStreamFactory is not null)
        {
            try
            {
                using Stream? stream = Options.LicenseStreamFactory();
                if (stream is null)
                {
                    warnings.Add("Aspose license stream factory returned null; falling back to Evaluation Mode.");
                    return null;
                }

                using var ms = new MemoryStream();
                stream.CopyTo(ms);
                byte[] bytes = ms.ToArray();
                if (bytes.Length == 0)
                {
                    warnings.Add("Aspose license stream was empty; falling back to Evaluation Mode.");
                    return null;
                }

                return bytes;
            }
            catch (Exception ex)
            {
                warnings.Add($"Failed to read Aspose license stream ({ex.Message}); falling back to Evaluation Mode.");
                return null;
            }
        }

        if (!string.IsNullOrWhiteSpace(Options.LicensePath))
        {
            string licensePath = Options.LicensePath.Trim();
            if (!File.Exists(licensePath))
            {
                warnings.Add($"Aspose license file '{licensePath}' was not found; falling back to Evaluation Mode.");
                return null;
            }

            try
            {
                byte[] bytes = File.ReadAllBytes(licensePath);
                if (bytes.Length == 0)
                {
                    warnings.Add($"Aspose license file '{licensePath}' is empty; falling back to Evaluation Mode.");
                    return null;
                }

                return bytes;
            }
            catch (Exception ex)
            {
                warnings.Add($"Failed to read Aspose license file '{licensePath}' ({ex.Message}); falling back to Evaluation Mode.");
                return null;
            }
        }

        return null;
    }

    private static bool TryApplyComponentLicense(
        string componentName,
        Action applyAction,
        List<string> warnings)
    {
        try
        {
            applyAction();
            return true;
        }
        catch (Exception ex)
        {
            warnings.Add($"{componentName} license activation failed ({ex.Message}); {componentName} will operate in Evaluation Mode.");
            return false;
        }
    }

    private void ApplyFontDirectories(List<string> warnings)
    {
        if (Options.FontDirectories.Count == 0)
        {
            return;
        }

        var validDirectories = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (string rawDir in Options.FontDirectories)
        {
            if (string.IsNullOrWhiteSpace(rawDir))
            {
                continue;
            }

            string fullDir = Path.GetFullPath(rawDir.Trim());
            if (!Directory.Exists(fullDir))
            {
                warnings.Add($"Custom font directory '{rawDir}' does not exist and was skipped.");
                continue;
            }

            if (seen.Add(fullDir))
            {
                validDirectories.Add(fullDir);
            }
        }

        if (validDirectories.Count == 0)
        {
            return;
        }

        bool recursive = Options.ScanFontSubdirectories;

        TryConfigureComponentFonts(
            "Aspose.Words",
            () => ConfigureWordsFonts(validDirectories, recursive),
            warnings);

        TryConfigureComponentFonts(
            "Aspose.Cells",
            () => ConfigureCellsFonts(validDirectories, recursive),
            warnings);

        TryConfigureComponentFonts(
            "Aspose.Slides",
            () => ConfigureSlidesFonts(validDirectories),
            warnings);

        TryConfigureComponentFonts(
            "Aspose.PDF",
            () => ConfigurePdfFonts(validDirectories, recursive),
            warnings);
    }

    private static void TryConfigureComponentFonts(
        string componentName,
        Action configureAction,
        List<string> warnings)
    {
        try
        {
            configureAction();
        }
        catch (Exception ex)
        {
            warnings.Add($"Failed to register custom font directories for {componentName}: {ex.Message}");
        }
    }

    private static void ConfigureWordsFonts(IReadOnlyList<string> directories, bool recursive)
    {
        var defaultSettings = global::Aspose.Words.Fonts.FontSettings.DefaultInstance;
        var currentSources = defaultSettings.GetFontsSources();
        var updatedSources = new List<global::Aspose.Words.Fonts.FontSourceBase>(currentSources.Length + directories.Count);

        if (currentSources.Length == 0)
        {
            updatedSources.Add(new global::Aspose.Words.Fonts.SystemFontSource());
        }
        else
        {
            updatedSources.AddRange(currentSources);
        }

        var existingFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var source in updatedSources)
        {
            if (source is global::Aspose.Words.Fonts.FolderFontSource folderSource)
            {
                existingFolders.Add(Path.GetFullPath(folderSource.FolderPath));
            }
        }

        bool changed = false;
        foreach (string dir in directories)
        {
            if (existingFolders.Add(dir))
            {
                updatedSources.Add(new global::Aspose.Words.Fonts.FolderFontSource(dir, recursive));
                changed = true;
            }
        }

        if (changed)
        {
            defaultSettings.SetFontsSources([.. updatedSources]);
        }
    }

    private static void ConfigureCellsFonts(IReadOnlyList<string> directories, bool recursive)
    {
        var currentSources = global::Aspose.Cells.FontConfigs.GetFontSources();
        var updatedSources = new List<global::Aspose.Cells.FontSourceBase>();

        if (currentSources is { Length: > 0 })
        {
            updatedSources.AddRange(currentSources);
        }

        var existingFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var source in updatedSources)
        {
            if (source is global::Aspose.Cells.FolderFontSource folderSource)
            {
                existingFolders.Add(Path.GetFullPath(folderSource.FolderPath));
            }
        }

        bool changed = false;
        foreach (string dir in directories)
        {
            if (existingFolders.Add(dir))
            {
                updatedSources.Add(new global::Aspose.Cells.FolderFontSource(dir, recursive));
                changed = true;
            }
        }

        if (changed)
        {
            global::Aspose.Cells.FontConfigs.SetFontSources([.. updatedSources]);
        }
    }

    private static void ConfigureSlidesFonts(IReadOnlyList<string> directories)
    {
        string[] existingFolders = global::Aspose.Slides.FontsLoader.GetFontFolders();
        var existingSet = new HashSet<string>(
            existingFolders.Select(static f => Path.GetFullPath(f)),
            StringComparer.OrdinalIgnoreCase);

        var foldersToAdd = directories.Where(dir => existingSet.Add(dir)).ToArray();
        if (foldersToAdd.Length > 0)
        {
            global::Aspose.Slides.FontsLoader.LoadExternalFonts(foldersToAdd);
        }
    }

    private static void ConfigurePdfFonts(IReadOnlyList<string> directories, bool recursive)
    {
        var sources = global::Aspose.Pdf.Text.FontRepository.Sources;
        var existingFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (global::Aspose.Pdf.Text.FontSource source in sources)
        {
            if (source is global::Aspose.Pdf.Text.FolderFontSource folderSource &&
                !string.IsNullOrWhiteSpace(folderSource.FolderPath))
            {
                existingFolders.Add(Path.GetFullPath(folderSource.FolderPath));
            }
        }

        foreach (string dir in directories)
        {
            if (existingFolders.Add(dir))
            {
                sources.Add(new global::Aspose.Pdf.Text.FolderFontSource(dir));
            }

            if (!recursive)
            {
                continue;
            }

            foreach (string subDir in Directory.EnumerateDirectories(dir, "*", SearchOption.AllDirectories))
            {
                string fullSubDir = Path.GetFullPath(subDir);
                if (existingFolders.Add(fullSubDir))
                {
                    sources.Add(new global::Aspose.Pdf.Text.FolderFontSource(fullSubDir));
                }
            }
        }
    }
}
