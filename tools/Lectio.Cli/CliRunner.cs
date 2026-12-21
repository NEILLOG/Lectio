using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Lectio.Abstractions;
using Lectio.Extensions.DI;
using Microsoft.Extensions.DependencyInjection;

namespace Lectio.Cli;

/// <summary>
/// Executes the <c>lectio</c> CLI pipeline, writing <c>parsed.md</c> and <c>chunks.json</c>
/// and printing a concise verification summary.
/// </summary>
public static class CliRunner
{
    private static readonly JsonSerializerOptions ChunksJsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>
    /// Parses CLI arguments and executes the requested command.
    /// </summary>
    /// <param name="args">Command-line arguments.</param>
    /// <param name="stdout">Standard output writer.</param>
    /// <param name="stderr">Standard error writer.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Process exit code (<c>0</c> on success, non-zero on error).</returns>
    public static async Task<int> RunAsync(
        IReadOnlyList<string> args,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(stdout);
        ArgumentNullException.ThrowIfNull(stderr);

        CliCommandResult parsedCommand = CliCommandParser.Parse(args);
        if (parsedCommand.ShowHelp)
        {
            await stdout.WriteLineAsync(CliCommandParser.HelpText).ConfigureAwait(false);
            return 0;
        }

        if (parsedCommand.ErrorMessage is not null || parsedCommand.ParseOptions is null)
        {
            await stderr.WriteLineAsync($"Error: {parsedCommand.ErrorMessage ?? "Invalid arguments."}").ConfigureAwait(false);
            await stderr.WriteLineAsync("Run 'lectio --help' for usage information.").ConfigureAwait(false);
            return 1;
        }

        CliParseOptions options = parsedCommand.ParseOptions;
        string fullInputPath = Path.GetFullPath(options.InputFilePath);
        if (!File.Exists(fullInputPath))
        {
            await stderr.WriteLineAsync($"Error: Input file '{fullInputPath}' does not exist.").ConfigureAwait(false);
            return 1;
        }

        string fileName = Path.GetFileName(fullInputPath);
        string outputDirectory = string.IsNullOrWhiteSpace(options.OutputDirectory)
            ? Path.Combine(Environment.CurrentDirectory, "cli-output", Path.GetFileNameWithoutExtension(fullInputPath))
            : Path.GetFullPath(options.OutputDirectory);

        try
        {
            await using ServiceProvider serviceProvider = BuildServiceProvider(options);
            ILectioPipeline pipeline = serviceProvider.GetRequiredService<ILectioPipeline>();

            bool enableVision = !string.IsNullOrWhiteSpace(options.VisionUrl);
            var request = new ParseRequest(fileName)
            {
                EnableVision = enableVision,
            };

            var chunkDefaults = new ChunkOptions();
            var pipelineOptions = new PipelineOptions
            {
                EnableVision = enableVision,
                ChunkOptions = new ChunkOptions
                {
                    MaxTokens = options.MaxTokens ?? chunkDefaults.MaxTokens,
                    OverlapTokens = options.OverlapTokens ?? chunkDefaults.OverlapTokens,
                },
            };

            PipelineResult result;
            await using (FileStream stream = File.OpenRead(fullInputPath))
            {
                result = await pipeline.ProcessAsync(stream, request, pipelineOptions, cancellationToken).ConfigureAwait(false);
            }

            Directory.CreateDirectory(outputDirectory);

            string parsedMarkdownPath = Path.Combine(outputDirectory, "parsed.md");
            string chunksJsonPath = Path.Combine(outputDirectory, "chunks.json");

            string markdown = MarkdownDocumentRenderer.Render(result.Document);
            await File.WriteAllTextAsync(parsedMarkdownPath, markdown, Utf8NoBom, cancellationToken).ConfigureAwait(false);

            int totalTokens = result.Chunks.Sum(static c => c.EstimatedTokens);
            var chunksPayload = new CliChunksOutput
            {
                FileName = result.Document.FileName,
                FileExtension = result.Document.FileExtension,
                DocumentKind = result.Document.DocumentKind,
                ParserName = result.Document.ParserName,
                Engine = options.Engine == CliEngine.Aspose ? "aspose" : "opensource",
                ChunkCount = result.Chunks.Count,
                TotalEstimatedTokens = totalTokens,
                Metadata = result.Document.Metadata,
                Warnings = result.Document.Warnings,
                Chunks = result.Chunks,
            };

            string chunksJson = JsonSerializer.Serialize(chunksPayload, ChunksJsonOptions);
            await File.WriteAllTextAsync(chunksJsonPath, chunksJson, Utf8NoBom, cancellationToken).ConfigureAwait(false);

            await stdout.WriteLineAsync($"File:     {fullInputPath}").ConfigureAwait(false);
            await stdout.WriteLineAsync($"Engine:   {chunksPayload.Engine}").ConfigureAwait(false);
            await stdout.WriteLineAsync($"Parser:   {result.Document.ParserName ?? "Unknown"} ({result.Document.DocumentKind})").ConfigureAwait(false);
            await stdout.WriteLineAsync($"Sections: {result.Document.Sections.Count}").ConfigureAwait(false);
            await stdout.WriteLineAsync($"Chunks:   {result.Chunks.Count} (Estimated tokens: {totalTokens})").ConfigureAwait(false);
            await stdout.WriteLineAsync($"Warnings: {result.Document.Warnings.Count}").ConfigureAwait(false);
            await stdout.WriteLineAsync($"Output:   {outputDirectory}").ConfigureAwait(false);
            await stdout.WriteLineAsync($"  - {parsedMarkdownPath}").ConfigureAwait(false);
            await stdout.WriteLineAsync($"  - {chunksJsonPath}").ConfigureAwait(false);

            return 0;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await stderr.WriteLineAsync("Operation cancelled.").ConfigureAwait(false);
            return 1;
        }
        catch (LectioException ex)
        {
            await stderr.WriteLineAsync($"Error processing '{fullInputPath}' [{ex.Code}]: {ex.Message}").ConfigureAwait(false);
            return 1;
        }
        catch (Exception ex)
        {
            await stderr.WriteLineAsync($"Error processing '{fullInputPath}': {ex.Message}").ConfigureAwait(false);
            return 1;
        }
    }

    private static ServiceProvider BuildServiceProvider(CliParseOptions options)
    {
        var services = new ServiceCollection();
        ILectioBuilder builder = services.AddLectio().UseTextParsers();

        if (options.Engine == CliEngine.Aspose)
        {
            builder.UseAsposeParsers(license =>
            {
                if (!string.IsNullOrWhiteSpace(options.LicensePath))
                {
                    license.LicensePath = options.LicensePath;
                }

                foreach (string fontDir in options.FontDirectories)
                {
                    license.FontDirectories.Add(fontDir);
                }
            });
        }
        else
        {
            builder.UseOpenSourceParsers();
        }

        if (!string.IsNullOrWhiteSpace(options.VisionUrl))
        {
            builder.UseOpenAiVision(vision =>
            {
                vision.Endpoint = options.VisionUrl;
                if (!string.IsNullOrWhiteSpace(options.VisionModel))
                {
                    vision.Model = options.VisionModel;
                }

                if (!string.IsNullOrWhiteSpace(options.VisionKey))
                {
                    vision.ApiKey = options.VisionKey;
                }
            });
        }

        builder.UseDefaultChunker();
        return services.BuildServiceProvider();
    }

    private sealed record CliChunksOutput
    {
        public required string FileName { get; init; }
        public required string FileExtension { get; init; }
        public required DocumentKind DocumentKind { get; init; }
        public string? ParserName { get; init; }
        public required string Engine { get; init; }
        public required int ChunkCount { get; init; }
        public required int TotalEstimatedTokens { get; init; }
        public required IReadOnlyDictionary<string, string> Metadata { get; init; }
        public required IReadOnlyList<string> Warnings { get; init; }
        public required IReadOnlyList<DocumentChunk> Chunks { get; init; }
    }
}
