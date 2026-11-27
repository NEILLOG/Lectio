using System.Text;
using System.Text.Json;
using Lectio.Cli;
using Xunit;

namespace Lectio.Extensions.DI.Tests;

public sealed class LectioCliTests
{
    [Theory]
    [InlineData("--help")]
    [InlineData("-h")]
    public void Parse_HelpFlag_SetsShowHelp(string flag)
    {
        CliCommandResult result = CliCommandParser.Parse([flag]);

        Assert.True(result.ShowHelp);
        Assert.Null(result.ErrorMessage);
    }

    [Fact]
    public void Parse_AllOptions_ParsesCorrectly()
    {
        CliCommandResult result = CliCommandParser.Parse([
            "parse",
            "docs/spec.pdf",
            "--engine", "aspose",
            "--license", "/secrets/Aspose.Total.lic",
            "--font-dir", "/usr/share/fonts/noto",
            "--font-dir=/custom/fonts",
            "--vision-url", "http://localhost:8000/v1",
            "--vision-model", "Qwen2.5-VL-7B",
            "--vision-key", "sk-test",
            "--max-tokens", "768",
            "--overlap-tokens", "96",
            "--out", "/tmp/out-dir",
        ]);

        Assert.False(result.ShowHelp);
        Assert.Null(result.ErrorMessage);
        CliParseOptions opts = Assert.IsType<CliParseOptions>(result.ParseOptions);
        Assert.Equal("docs/spec.pdf", opts.InputFilePath);
        Assert.Equal(CliEngine.Aspose, opts.Engine);
        Assert.Equal("/secrets/Aspose.Total.lic", opts.LicensePath);
        Assert.Equal(["/usr/share/fonts/noto", "/custom/fonts"], opts.FontDirectories);
        Assert.Equal("http://localhost:8000/v1", opts.VisionUrl);
        Assert.Equal("Qwen2.5-VL-7B", opts.VisionModel);
        Assert.Equal("sk-test", opts.VisionKey);
        Assert.Equal(768, opts.MaxTokens);
        Assert.Equal(96, opts.OverlapTokens);
        Assert.Equal("/tmp/out-dir", opts.OutputDirectory);
    }

    [Theory]
    [InlineData("unknown", "foo.txt")]
    [InlineData("parse")]
    [InlineData("parse", "a.txt", "--engine", "invalid")]
    [InlineData("parse", "a.txt", "--max-tokens", "0")]
    [InlineData("parse", "a.txt", "--overlap-tokens", "-1")]
    [InlineData("parse", "a.txt", "--unknown-flag", "123")]
    public void Parse_InvalidArguments_ReturnsError(params string[] args)
    {
        CliCommandResult result = CliCommandParser.Parse(args);

        Assert.False(result.ShowHelp);
        Assert.NotNull(result.ErrorMessage);
        Assert.Null(result.ParseOptions);
    }

    [Fact]
    public async Task RunAsync_MarkdownWithTraditionalChinese_WritesParsedMdAndUnescapedChunksJson()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"lectio-cli-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            string inputFile = Path.Combine(tempRoot, "架構指南.md");
            string outputDir = Path.Combine(tempRoot, "output");
            string content =
                """
                # 系統架構文件

                這是繁體中文的段落說明，用於驗證輸出 JSON 不會被轉義為 Unicode 跳脫碼。

                | 模組 | 責任 |
                | --- | --- |
                | Lectio.Vision | 視覺語言模型轉錄 |
                """;
            await File.WriteAllTextAsync(inputFile, content, new UTF8Encoding(false));

            using var stdout = new StringWriter();
            using var stderr = new StringWriter();

            int exitCode = await CliRunner.RunAsync(
                ["parse", inputFile, "--engine", "opensource", "--max-tokens", "256", "--overlap-tokens", "32", "--out", outputDir],
                stdout,
                stderr);

            Assert.Equal(0, exitCode);
            Assert.Equal(string.Empty, stderr.ToString());

            string parsedMdPath = Path.Combine(outputDir, "parsed.md");
            string chunksJsonPath = Path.Combine(outputDir, "chunks.json");
            Assert.True(File.Exists(parsedMdPath));
            Assert.True(File.Exists(chunksJsonPath));

            string parsedMd = await File.ReadAllTextAsync(parsedMdPath);
            Assert.Contains("系統架構文件", parsedMd, StringComparison.Ordinal);
            Assert.Contains("Lectio.Vision", parsedMd, StringComparison.Ordinal);

            string chunksJson = await File.ReadAllTextAsync(chunksJsonPath);
            // Verify Traditional Chinese is readable and NOT escaped as \uXXXX
            Assert.Contains("系統架構文件", chunksJson, StringComparison.Ordinal);
            Assert.DoesNotContain("\\u7cfb\\u7d71", chunksJson, StringComparison.OrdinalIgnoreCase);

            using JsonDocument jsonDoc = JsonDocument.Parse(chunksJson);
            JsonElement root = jsonDoc.RootElement;
            Assert.Equal("opensource", root.GetProperty("engine").GetString());
            Assert.True(root.GetProperty("chunkCount").GetInt32() >= 1);
            Assert.True(root.GetProperty("chunks").GetArrayLength() >= 1);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }
}
