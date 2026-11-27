using System.Text;
using Lectio.Abstractions;
using Xunit;

namespace Lectio.Parsers.Aspose.Tests;

[Collection("AsposeGlobalState")]
public sealed class AsposeLicenseBootstrapperTests
{
    [Fact]
    public void EnsureInitialized_WithoutLicense_EntersEvaluationModeCleanly()
    {
        var bootstrapper = new AsposeLicenseBootstrapper();

        bootstrapper.EnsureInitialized();

        Assert.True(bootstrapper.IsInitialized);
        Assert.False(bootstrapper.IsLicensed);
        Assert.True(bootstrapper.IsEvaluationMode);
        Assert.False(bootstrapper.IsWordsLicensed);
        Assert.False(bootstrapper.IsCellsLicensed);
        Assert.False(bootstrapper.IsSlidesLicensed);
        Assert.False(bootstrapper.IsPdfLicensed);
        Assert.Empty(bootstrapper.InitializationWarnings);
    }

    [Fact]
    public void EnsureInitialized_MissingLicenseFile_RecordsWarningAndFallsBackToEvaluationMode()
    {
        string missingPath = Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}.lic");
        var bootstrapper = new AsposeLicenseBootstrapper(new AsposeLicenseOptions
        {
            LicensePath = missingPath,
        });

        bootstrapper.EnsureInitialized();

        Assert.True(bootstrapper.IsInitialized);
        Assert.True(bootstrapper.IsEvaluationMode);
        Assert.False(bootstrapper.IsLicensed);
        Assert.Contains(bootstrapper.InitializationWarnings, w => w.Contains(missingPath, StringComparison.Ordinal));
    }

    [Fact]
    public void EnsureInitialized_InvalidLicenseStream_IsolatesComponentWarningsAndEntersEvaluationMode()
    {
        var bootstrapper = new AsposeLicenseBootstrapper(new AsposeLicenseOptions
        {
            LicenseStreamFactory = () => new MemoryStream(Encoding.UTF8.GetBytes("<License><Data>invalid</Data></License>")),
        });

        bootstrapper.EnsureInitialized();

        Assert.True(bootstrapper.IsInitialized);
        Assert.True(bootstrapper.IsEvaluationMode);
        Assert.False(bootstrapper.IsLicensed);
        Assert.Equal(4, bootstrapper.InitializationWarnings.Count);
        Assert.Contains(bootstrapper.InitializationWarnings, w => w.Contains("Aspose.Words", StringComparison.Ordinal));
        Assert.Contains(bootstrapper.InitializationWarnings, w => w.Contains("Aspose.Cells", StringComparison.Ordinal));
        Assert.Contains(bootstrapper.InitializationWarnings, w => w.Contains("Aspose.Slides", StringComparison.Ordinal));
        Assert.Contains(bootstrapper.InitializationWarnings, w => w.Contains("Aspose.PDF", StringComparison.Ordinal));
    }

    [Fact]
    public async Task EnsureInitialized_ConcurrentCalls_ExecutesFactoryOnlyOnce()
    {
        int invocationCount = 0;
        var bootstrapper = new AsposeLicenseBootstrapper(new AsposeLicenseOptions
        {
            LicenseStreamFactory = () =>
            {
                Interlocked.Increment(ref invocationCount);
                return new MemoryStream();
            },
        });

        Task[] tasks = Enumerable.Range(0, 16)
            .Select(_ => Task.Run(bootstrapper.EnsureInitialized))
            .ToArray();

        await Task.WhenAll(tasks);

        Assert.Equal(1, invocationCount);
        Assert.True(bootstrapper.IsInitialized);
        Assert.True(bootstrapper.IsEvaluationMode);
    }

    [Fact]
    public void EnsureInitialized_FontDirectories_RegistersExistingAndWarnsMissing()
    {
        string tempFontDir = Path.Combine(Path.GetTempPath(), $"lectio-fonts-{Guid.NewGuid():N}");
        string missingFontDir = Path.Combine(Path.GetTempPath(), $"lectio-missing-fonts-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempFontDir);

        try
        {
            var bootstrapper = new AsposeLicenseBootstrapper(new AsposeLicenseOptions
            {
                FontDirectories = [tempFontDir, missingFontDir],
                ScanFontSubdirectories = true,
            });

            bootstrapper.EnsureInitialized();

            Assert.True(bootstrapper.IsInitialized);
            Assert.Contains(bootstrapper.InitializationWarnings, w => w.Contains(missingFontDir, StringComparison.Ordinal));
            Assert.DoesNotContain(bootstrapper.InitializationWarnings, w => w.Contains(tempFontDir, StringComparison.Ordinal));
        }
        finally
        {
            if (Directory.Exists(tempFontDir))
            {
                Directory.Delete(tempFontDir, recursive: true);
            }
        }
    }

    [Fact]
    public void Parsers_DefaultPrioritiesAndCapabilities_MatchSpecification()
    {
        var wordParser = new AsposeWordParser();
        var excelParser = new AsposeExcelParser();
        var pptParser = new AsposePowerPointParser();
        var pdfParser = new AsposePdfParser();

        Assert.Equal(200, wordParser.Priority);
        Assert.Equal(200, excelParser.Priority);
        Assert.Equal(200, pptParser.Priority);
        Assert.Equal(200, pdfParser.Priority);

        Assert.Equal([".doc", ".docx", ".rtf"], wordParser.SupportedExtensions);
        Assert.Equal([".xls", ".xlsx", ".xlsm", ".ods"], excelParser.SupportedExtensions);
        Assert.Equal([".ppt", ".pptx"], pptParser.SupportedExtensions);
        Assert.Equal([".pdf"], pdfParser.SupportedExtensions);

        Assert.True(wordParser.Capabilities.SupportsLegacyFormats);
        Assert.True(wordParser.Capabilities.SupportsChartRendering);
        Assert.False(wordParser.Capabilities.SupportsPageRendering);
        Assert.False(wordParser.Capabilities.SupportsFormulaCalculation);

        Assert.True(excelParser.Capabilities.SupportsLegacyFormats);
        Assert.True(excelParser.Capabilities.SupportsChartRendering);
        Assert.True(excelParser.Capabilities.SupportsFormulaCalculation);
        Assert.False(excelParser.Capabilities.SupportsPageRendering);

        Assert.True(pptParser.Capabilities.SupportsPageRendering);
        Assert.True(pptParser.Capabilities.SupportsChartRendering);
        Assert.True(pptParser.Capabilities.SupportsLegacyFormats);
        Assert.False(pptParser.Capabilities.SupportsFormulaCalculation);

        Assert.True(pdfParser.Capabilities.SupportsPageRendering);
        Assert.False(pdfParser.Capabilities.SupportsChartRendering);
        Assert.False(pdfParser.Capabilities.SupportsLegacyFormats);
        Assert.False(pdfParser.Capabilities.SupportsFormulaCalculation);
    }
}
