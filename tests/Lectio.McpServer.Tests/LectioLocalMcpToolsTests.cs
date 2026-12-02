using System.Text.Json;
using Lectio.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol;
using Xunit;

namespace Lectio.McpServer.Tests;

public sealed class LectioLocalMcpToolsTests
{
    private static string FixturesDir => Path.Combine(AppContext.BaseDirectory, "fixtures");

    [Fact]
    public async Task ListSupportedFormatsAsync_ReturnsOpenSourceCapabilitiesAndAllowedDirs()
    {
        var cliOptions = McpServerCliOptions.Parse(["--allowed-dir", FixturesDir], _ => null);
        using ServiceProvider sp = BuildServiceProvider(cliOptions);
        var tools = new LectioLocalMcpTools(sp.GetRequiredService<OpenSourceDocumentService>());

        string json = await tools.ListSupportedFormatsAsync();

        using var doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;
        Assert.Equal("opensource", root.GetProperty("engine").GetString());
        Assert.False(root.GetProperty("visionEnabled").GetBoolean());
        Assert.Equal(50, root.GetProperty("maxFileSizeMb").GetInt32());

        string[] extensions = root.GetProperty("supportedExtensions")
            .EnumerateArray()
            .Select(static x => x.GetString()!)
            .ToArray();

        Assert.Contains(".docx", extensions);
        Assert.Contains(".xlsx", extensions);
        Assert.Contains(".xls", extensions);
        Assert.Contains(".pptx", extensions);
        Assert.Contains(".pdf", extensions);
        Assert.Contains(".txt", extensions);
        Assert.Contains(".csv", extensions);

        string[] allowedDirs = root.GetProperty("allowedDirectories")
            .EnumerateArray()
            .Select(static x => x.GetString()!)
            .ToArray();
        Assert.Single(allowedDirs);
        Assert.Equal(Path.GetFullPath(FixturesDir), allowedDirs[0]);

        Assert.True(root.GetProperty("parsers").GetArrayLength() >= 7);
    }

    [Fact]
    public async Task ParseDocumentAsync_ComplexExcel_ReturnsMarkdownAndTable()
    {
        var cliOptions = McpServerCliOptions.Parse(["--allowed-dir", FixturesDir], _ => null);
        using ServiceProvider sp = BuildServiceProvider(cliOptions);
        var tools = new LectioLocalMcpTools(sp.GetRequiredService<OpenSourceDocumentService>());

        string excelPath = Path.Combine(FixturesDir, "complex_excel.xlsx");
        string json = await tools.ParseDocumentAsync(excelPath);

        using var doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;
        Assert.Equal("complex_excel.xlsx", root.GetProperty("fileName").GetString());
        Assert.Equal("OpenSourceExcelParser", root.GetProperty("parserName").GetString());
        Assert.Equal("Excel", root.GetProperty("documentKind").GetString());
        Assert.False(root.GetProperty("truncated").GetBoolean());
        Assert.True(root.GetProperty("sectionCount").GetInt32() > 0);

        string markdown = root.GetProperty("markdown").GetString()!;
        Assert.Contains("complex_excel.xlsx", markdown, StringComparison.Ordinal);
        Assert.Contains("<table", markdown, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ParseDocumentAsync_StructuredWord_RespectsMaxCharsTruncation()
    {
        var cliOptions = McpServerCliOptions.Parse(["--allowed-dir", FixturesDir], _ => null);
        using ServiceProvider sp = BuildServiceProvider(cliOptions);
        var tools = new LectioLocalMcpTools(sp.GetRequiredService<OpenSourceDocumentService>());

        string wordPath = Path.Combine(FixturesDir, "structured_word.docx");
        string fullJson = await tools.ParseDocumentAsync(wordPath);
        string truncatedJson = await tools.ParseDocumentAsync(wordPath, maxChars: 120);

        using var fullDoc = JsonDocument.Parse(fullJson);
        Assert.Equal("OpenXmlWordParser", fullDoc.RootElement.GetProperty("parserName").GetString());
        Assert.Equal("Word", fullDoc.RootElement.GetProperty("documentKind").GetString());
        Assert.False(fullDoc.RootElement.GetProperty("truncated").GetBoolean());

        using var truncDoc = JsonDocument.Parse(truncatedJson);
        Assert.True(truncDoc.RootElement.GetProperty("truncated").GetBoolean());
        string truncatedMarkdown = truncDoc.RootElement.GetProperty("markdown").GetString()!;
        Assert.Equal(120, truncatedMarkdown.Length);
    }

    [Fact]
    public async Task ParseDocumentAsync_SampleBig5_ReturnsUnescapedTraditionalChineseJson()
    {
        var cliOptions = McpServerCliOptions.Parse(["--allowed-dir", FixturesDir], _ => null);
        using ServiceProvider sp = BuildServiceProvider(cliOptions);
        var tools = new LectioLocalMcpTools(sp.GetRequiredService<OpenSourceDocumentService>());

        string txtPath = Path.Combine(FixturesDir, "sample_big5.txt");
        string json = await tools.ParseDocumentAsync(txtPath);

        Assert.DoesNotContain("\\u", json, StringComparison.OrdinalIgnoreCase);

        using var doc = JsonDocument.Parse(json);
        Assert.Equal("PlainTextParser", doc.RootElement.GetProperty("parserName").GetString());
        Assert.Equal("Text", doc.RootElement.GetProperty("documentKind").GetString());
        string markdown = doc.RootElement.GetProperty("markdown").GetString()!;
        Assert.False(string.IsNullOrWhiteSpace(markdown));
    }

    [Fact]
    public async Task ChunkDocumentAsync_ComplexExcelAndWord_ReturnsValidChunksAndClampsParameters()
    {
        var cliOptions = McpServerCliOptions.Parse(["--allowed-dir", FixturesDir], _ => null);
        using ServiceProvider sp = BuildServiceProvider(cliOptions);
        var tools = new LectioLocalMcpTools(sp.GetRequiredService<OpenSourceDocumentService>());

        string wordPath = Path.Combine(FixturesDir, "structured_word.docx");
        string json = await tools.ChunkDocumentAsync(
            wordPath,
            maxTokens: 10,       // clamped to 64
            overlapTokens: 9999, // clamped to 512
            injectTableHeaders: true,
            slideAsSingleChunk: true,
            enableVision: false);

        using var doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;
        Assert.Equal("structured_word.docx", root.GetProperty("fileName").GetString());
        Assert.Equal("OpenXmlWordParser", root.GetProperty("parserName").GetString());
        int chunkCount = root.GetProperty("chunkCount").GetInt32();
        Assert.True(chunkCount > 0);
        Assert.True(root.GetProperty("totalEstimatedTokens").GetInt32() > 0);
        Assert.Equal(chunkCount, root.GetProperty("chunks").GetArrayLength());
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task ParseDocumentAsync_BlankPath_ThrowsMcpException(string path)
    {
        var cliOptions = McpServerCliOptions.Parse([], _ => null);
        using ServiceProvider sp = BuildServiceProvider(cliOptions);
        var tools = new LectioLocalMcpTools(sp.GetRequiredService<OpenSourceDocumentService>());

        await Assert.ThrowsAsync<McpException>(() => tools.ParseDocumentAsync(path));
    }

    [Fact]
    public async Task ParseDocumentAsync_MissingFileOrDisallowedOrUnsupportedExtension_ThrowsMcpException()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"lectio-mcp-unit-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string unsupportedFile = Path.Combine(tempDir, "archive.xyz");
        File.WriteAllText(unsupportedFile, "binary-ish");

        try
        {
            var restrictedOptions = McpServerCliOptions.Parse(["--allowed-dir", FixturesDir], _ => null);
            using ServiceProvider restrictedSp = BuildServiceProvider(restrictedOptions);
            var restrictedTools = new LectioLocalMcpTools(restrictedSp.GetRequiredService<OpenSourceDocumentService>());

            await Assert.ThrowsAsync<McpException>(() =>
                restrictedTools.ParseDocumentAsync(Path.Combine(FixturesDir, "does_not_exist.docx")));
            await Assert.ThrowsAsync<McpException>(() =>
                restrictedTools.ParseDocumentAsync(unsupportedFile));
            await Assert.ThrowsAsync<McpException>(() =>
                restrictedTools.ParseDocumentAsync(Path.Combine(FixturesDir, "..", "Lectio.McpServer.Tests.deps.json")));

            var openOptions = McpServerCliOptions.Parse([], _ => null);
            using ServiceProvider openSp = BuildServiceProvider(openOptions);
            var openTools = new LectioLocalMcpTools(openSp.GetRequiredService<OpenSourceDocumentService>());

            await Assert.ThrowsAsync<McpException>(() => openTools.ParseDocumentAsync(unsupportedFile));
            await Assert.ThrowsAsync<McpException>(() =>
                openTools.ParseDocumentAsync(Path.Combine(FixturesDir, "sample_big5.txt"), maxChars: 0));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task ParseDocumentAsync_FileExceedingMaxSize_ThrowsMcpException()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"lectio-mcp-size-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string bigTxt = Path.Combine(tempDir, "too_big.txt");
        await File.WriteAllBytesAsync(bigTxt, new byte[2 * 1024 * 1024]);

        try
        {
            var cliOptions = McpServerCliOptions.Parse(
                ["--allowed-dir", tempDir, "--max-file-size-mb", "1"],
                _ => null);
            using ServiceProvider sp = BuildServiceProvider(cliOptions);
            var tools = new LectioLocalMcpTools(sp.GetRequiredService<OpenSourceDocumentService>());

            var ex = await Assert.ThrowsAsync<McpException>(() => tools.ParseDocumentAsync(bigTxt));
            Assert.Contains("exceeds", ex.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private static ServiceProvider BuildServiceProvider(McpServerCliOptions options)
    {
        var services = new ServiceCollection();
        services.AddOpenSourceLectioServices(options);
        return services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true,
        });
    }
}
