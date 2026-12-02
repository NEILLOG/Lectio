using System.Diagnostics;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Xunit;

namespace Lectio.McpServer.Tests;

public sealed class LectioMcpServerStdioE2ETests
{
    private static string FixturesDir => Path.Combine(AppContext.BaseDirectory, "fixtures");

    [Fact]
    public async Task StdioServer_InitializeListToolsAndCallTools_WorksEndToEndWithCleanStdout()
    {
        var stderrLines = new List<string>();
        (string command, string[] baseArgs) = ResolveServerLaunchCommand();

        var transport = new StdioClientTransport(new StdioClientTransportOptions
        {
            Command = command,
            Arguments = [.. baseArgs, "--allowed-dir", FixturesDir],
            WorkingDirectory = AppContext.BaseDirectory,
            ShutdownTimeout = TimeSpan.FromSeconds(5),
            StandardErrorLines = line =>
            {
                lock (stderrLines)
                {
                    stderrLines.Add(line);
                }
            },
        });

        await using McpClient client = await McpClient.CreateAsync(transport);

        Assert.NotNull(client.ServerInfo);
        Assert.Equal("lectio-mcp", client.ServerInfo.Name);
        Assert.Equal("0.1.0", client.ServerInfo.Version);

        IList<McpClientTool> tools = await client.ListToolsAsync();
        var toolNames = tools.Select(static t => t.Name).ToHashSet(StringComparer.Ordinal);
        Assert.Equal(3, toolNames.Count);
        Assert.Contains("parse_document", toolNames);
        Assert.Contains("chunk_document", toolNames);
        Assert.Contains("list_supported_formats", toolNames);

        CallToolResult formatsResult = await client.CallToolAsync("list_supported_formats");
        Assert.NotEqual(true, formatsResult.IsError);
        string formatsJson = ExtractSingleTextPayload(formatsResult);
        using (JsonDocument formatsDoc = JsonDocument.Parse(formatsJson))
        {
            Assert.Equal("opensource", formatsDoc.RootElement.GetProperty("engine").GetString());
            Assert.False(formatsDoc.RootElement.GetProperty("visionEnabled").GetBoolean());
        }

        string excelPath = Path.Combine(FixturesDir, "complex_excel.xlsx");
        CallToolResult parseResult = await client.CallToolAsync(
            "parse_document",
            new Dictionary<string, object?>
            {
                ["filePath"] = excelPath,
                ["enableVision"] = false,
            });

        Assert.NotEqual(true, parseResult.IsError);
        string parseJson = ExtractSingleTextPayload(parseResult);
        Assert.DoesNotContain("\\u", parseJson, StringComparison.OrdinalIgnoreCase);

        using (JsonDocument parseDoc = JsonDocument.Parse(parseJson))
        {
            Assert.Equal("complex_excel.xlsx", parseDoc.RootElement.GetProperty("fileName").GetString());
            Assert.Equal("OpenSourceExcelParser", parseDoc.RootElement.GetProperty("parserName").GetString());
            Assert.Equal("Excel", parseDoc.RootElement.GetProperty("documentKind").GetString());
            string markdown = parseDoc.RootElement.GetProperty("markdown").GetString()!;
            Assert.Contains("<table", markdown, StringComparison.OrdinalIgnoreCase);
        }

        string wordPath = Path.Combine(FixturesDir, "structured_word.docx");
        CallToolResult chunkResult = await client.CallToolAsync(
            "chunk_document",
            new Dictionary<string, object?>
            {
                ["filePath"] = wordPath,
                ["maxTokens"] = 256,
                ["overlapTokens"] = 32,
            });

        Assert.NotEqual(true, chunkResult.IsError);
        string chunkJson = ExtractSingleTextPayload(chunkResult);
        using (JsonDocument chunkDoc = JsonDocument.Parse(chunkJson))
        {
            Assert.Equal("structured_word.docx", chunkDoc.RootElement.GetProperty("fileName").GetString());
            Assert.True(chunkDoc.RootElement.GetProperty("chunkCount").GetInt32() > 0);
        }

        CallToolResult deniedResult = await client.CallToolAsync(
            "parse_document",
            new Dictionary<string, object?>
            {
                ["filePath"] = Path.Combine(AppContext.BaseDirectory, "lectio-mcp.deps.json"),
            });

        Assert.True(deniedResult.IsError);
        string deniedMessage = ExtractSingleTextPayload(deniedResult);
        Assert.Contains("outside the configured allowed directories", deniedMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("--help", "mcpServers")]
    [InlineData("--version", "lectio-mcp 0.1.0")]
    public async Task CliProcess_HelpAndVersion_ExitZeroWithExpectedStdout(string flag, string expectedSubstring)
    {
        (string command, string[] baseArgs) = ResolveServerLaunchCommand();

        var startInfo = new ProcessStartInfo
        {
            FileName = command,
            WorkingDirectory = AppContext.BaseDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };

        foreach (string arg in baseArgs)
        {
            startInfo.ArgumentList.Add(arg);
        }

        startInfo.ArgumentList.Add(flag);

        using Process process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Failed to start lectio-mcp process.");

        string stdout = await process.StandardOutput.ReadToEndAsync();
        string stderr = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();

        Assert.Equal(0, process.ExitCode);
        Assert.True(string.IsNullOrWhiteSpace(stderr), $"Expected empty stderr, got: {stderr}");
        Assert.Contains(expectedSubstring, stdout, StringComparison.Ordinal);
    }

    private static (string Command, string[] BaseArgs) ResolveServerLaunchCommand()
    {
        string exeName = OperatingSystem.IsWindows() ? "lectio-mcp.exe" : "lectio-mcp";
        string apphostPath = Path.Combine(AppContext.BaseDirectory, exeName);
        if (File.Exists(apphostPath))
        {
            return (apphostPath, []);
        }

        string dllPath = Path.Combine(AppContext.BaseDirectory, "lectio-mcp.dll");
        if (File.Exists(dllPath))
        {
            return ("dotnet", [dllPath]);
        }

        throw new FileNotFoundException(
            $"Could not locate '{exeName}' or 'lectio-mcp.dll' in '{AppContext.BaseDirectory}'.");
    }

    private static string ExtractSingleTextPayload(CallToolResult result)
    {
        TextContentBlock textBlock = Assert.Single(result.Content.OfType<TextContentBlock>());
        return textBlock.Text;
    }
}
