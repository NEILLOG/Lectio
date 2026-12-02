using ModelContextProtocol;
using Xunit;

namespace Lectio.McpServer.Tests;

public sealed class McpServerCliOptionsTests
{
    [Fact]
    public void Parse_DefaultArgs_UsesExpectedDefaults()
    {
        McpServerCliOptions options = McpServerCliOptions.Parse([], _ => null);

        Assert.Null(options.ErrorMessage);
        Assert.False(options.ShowHelp);
        Assert.False(options.ShowVersion);
        Assert.Empty(options.AllowedDirectories);
        Assert.Null(options.VisionUrl);
        Assert.Null(options.VisionModel);
        Assert.Null(options.VisionKey);
        Assert.False(options.HasVisionConfigured);
        Assert.Equal(50, options.MaxFileSizeMb);
        Assert.Equal(50L * 1024 * 1024, options.MaxFileSizeBytes);
    }

    [Theory]
    [InlineData("--help")]
    [InlineData("-h")]
    public void Parse_HelpFlag_SetsShowHelp(string flag)
    {
        McpServerCliOptions options = McpServerCliOptions.Parse([flag], _ => null);

        Assert.True(options.ShowHelp);
        Assert.Null(options.ErrorMessage);
    }

    [Fact]
    public void Parse_VersionFlag_SetsShowVersion()
    {
        McpServerCliOptions options = McpServerCliOptions.Parse(["--version"], _ => null);

        Assert.True(options.ShowVersion);
        Assert.Null(options.ErrorMessage);
    }

    [Fact]
    public void Parse_AllowedDirsAndEnvVars_CombinesAndDeduplicates()
    {
        string dirA = Path.Combine(Path.GetTempPath(), "lectio-mcp-test-a");
        string dirB = Path.Combine(Path.GetTempPath(), "lectio-mcp-test-b");
        string dirC = Path.Combine(Path.GetTempPath(), "lectio-mcp-test-c");

        var env = new Dictionary<string, string?>
        {
            ["LECTIO_MCP_ALLOWED_DIRS"] = $"{dirA}{Path.PathSeparator}{dirB}",
            ["LECTIO_VISION_ENDPOINT"] = "http://localhost:8000/v1",
            ["LECTIO_VISION_MODEL"] = "qwen-vl-env",
            ["LECTIO_VISION_API_KEY"] = "env-secret",
        };

        McpServerCliOptions options = McpServerCliOptions.Parse(
            [
                "--allowed-dir", dirB + Path.DirectorySeparatorChar,
                $"--allowed-dir={dirC}",
                "--vision-model", "qwen-vl-cli",
                "--max-file-size-mb", "128",
            ],
            key => env.GetValueOrDefault(key));

        Assert.Null(options.ErrorMessage);
        Assert.Equal(3, options.AllowedDirectories.Count);
        Assert.Contains(Path.GetFullPath(dirA), options.AllowedDirectories);
        Assert.Contains(Path.GetFullPath(dirB), options.AllowedDirectories);
        Assert.Contains(Path.GetFullPath(dirC), options.AllowedDirectories);
        Assert.Equal("http://localhost:8000/v1", options.VisionUrl);
        Assert.Equal("qwen-vl-cli", options.VisionModel);
        Assert.Equal("env-secret", options.VisionKey);
        Assert.True(options.HasVisionConfigured);
        Assert.Equal(128, options.MaxFileSizeMb);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-5")]
    [InlineData("not-a-number")]
    public void Parse_InvalidMaxFileSize_ReturnsError(string value)
    {
        McpServerCliOptions options = McpServerCliOptions.Parse(["--max-file-size-mb", value], _ => null);

        Assert.NotNull(options.ErrorMessage);
        Assert.Contains("--max-file-size-mb", options.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_UnknownOption_ReturnsError()
    {
        McpServerCliOptions options = McpServerCliOptions.Parse(["--unknown-flag", "123"], _ => null);

        Assert.NotNull(options.ErrorMessage);
        Assert.Contains("--unknown-flag", options.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void ValidateAndResolveFilePath_BlocksTraversalAndSiblingPrefixAttack()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"lectio-sec-{Guid.NewGuid():N}");
        string allowedDir = Path.Combine(tempRoot, "allowed");
        string siblingDir = Path.Combine(tempRoot, "allowed-sibling");

        Directory.CreateDirectory(allowedDir);
        Directory.CreateDirectory(siblingDir);

        string allowedFile = Path.Combine(allowedDir, "ok.txt");
        string siblingFile = Path.Combine(siblingDir, "secret.txt");
        string parentFile = Path.Combine(tempRoot, "outside.txt");

        File.WriteAllText(allowedFile, "ok");
        File.WriteAllText(siblingFile, "secret");
        File.WriteAllText(parentFile, "outside");

        try
        {
            McpServerCliOptions options = McpServerCliOptions.Parse(["--allowed-dir", allowedDir], _ => null);

            string resolved = options.ValidateAndResolveFilePath(allowedFile);
            Assert.Equal(Path.GetFullPath(allowedFile), resolved);

            string traversalPath = Path.Combine(allowedDir, "..", "outside.txt");
            Assert.Throws<McpException>(() => options.ValidateAndResolveFilePath(traversalPath));

            string siblingTraversal = Path.Combine(allowedDir, "..", "allowed-sibling", "secret.txt");
            Assert.Throws<McpException>(() => options.ValidateAndResolveFilePath(siblingTraversal));
            Assert.Throws<McpException>(() => options.ValidateAndResolveFilePath(siblingFile));
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }
}
