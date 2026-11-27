using System.Globalization;

namespace Lectio.Cli;

/// <summary>
/// Parser engine selection supported by the Lectio CLI.
/// </summary>
public enum CliEngine
{
    /// <summary>
    /// Use zero-commercial-license open-source parsers (<c>Lectio.Parsers.Text</c> + <c>Lectio.Parsers.OpenSource</c>).
    /// </summary>
    OpenSource = 0,

    /// <summary>
    /// Use enterprise Aspose parsers (<c>Lectio.Parsers.Text</c> + <c>Lectio.Parsers.Aspose</c>).
    /// </summary>
    Aspose = 1,
}

/// <summary>
/// Parsed CLI options for the <c>parse</c> command.
/// </summary>
public sealed record CliParseOptions
{
    /// <summary>
    /// Path to the input document file.
    /// </summary>
    public required string InputFilePath { get; init; }

    /// <summary>
    /// Selected parser engine (<c>opensource</c> or <c>aspose</c>).
    /// </summary>
    public CliEngine Engine { get; init; } = CliEngine.OpenSource;

    /// <summary>
    /// Optional path to an Aspose license file.
    /// </summary>
    public string? LicensePath { get; init; }

    /// <summary>
    /// Optional custom font directories passed to Aspose.
    /// </summary>
    public IReadOnlyList<string> FontDirectories { get; init; } = [];

    /// <summary>
    /// Optional OpenAI-compatible vision endpoint URL.
    /// </summary>
    public string? VisionUrl { get; init; }

    /// <summary>
    /// Optional vision model identifier.
    /// </summary>
    public string? VisionModel { get; init; }

    /// <summary>
    /// Optional vision API bearer key.
    /// </summary>
    public string? VisionKey { get; init; }

    /// <summary>
    /// Optional override for chunk maximum token budget.
    /// </summary>
    public int? MaxTokens { get; init; }

    /// <summary>
    /// Optional override for chunk overlap tokens.
    /// </summary>
    public int? OverlapTokens { get; init; }

    /// <summary>
    /// Optional output directory path.
    /// </summary>
    public string? OutputDirectory { get; init; }
}

/// <summary>
/// Result of parsing CLI arguments.
/// </summary>
public sealed record CliCommandResult
{
    /// <summary>
    /// Indicates whether help text should be printed and execution stopped cleanly.
    /// </summary>
    public bool ShowHelp { get; init; }

    /// <summary>
    /// Argument validation error message, if parsing failed.
    /// </summary>
    public string? ErrorMessage { get; init; }

    /// <summary>
    /// Parsed options for the <c>parse</c> command when valid.
    /// </summary>
    public CliParseOptions? ParseOptions { get; init; }
}

/// <summary>
/// Zero-dependency native command-line argument parser for <c>lectio</c>.
/// </summary>
public static class CliCommandParser
{
    /// <summary>
    /// Usage help text displayed by <c>--help</c> or <c>-h</c>.
    /// </summary>
    public const string HelpText =
        """
        Lectio CLI - Local document parsing, vision enrichment, and chunking inspection tool

        Usage:
          lectio parse <file> [options]
          lectio --help | -h

        Options:
          --engine <opensource|aspose>   Parser engine to use (default: opensource)
          --license <path>               Path to Aspose .lic license file (used with --engine aspose)
          --font-dir <dir>               Custom font directory for Aspose rendering (repeatable)
          --vision-url <url>             OpenAI-compatible VLM endpoint URL (enables vision enrichment)
          --vision-model <model>         Vision model name (default: gpt-4o-mini)
          --vision-key <key>             Optional API key for the vision endpoint
          --max-tokens <n>               Maximum tokens per chunk (default: 512)
          --overlap-tokens <n>           Overlap tokens between prose chunks (default: 64)
          --out <dir>                    Output directory (default: ./cli-output/<fileNameWithoutExt>)
          -h, --help                     Show this help message
        """;

    /// <summary>
    /// Parses raw command-line arguments into a <see cref="CliCommandResult"/>.
    /// </summary>
    /// <param name="args">Command-line arguments passed to the process.</param>
    /// <returns>The parsed command outcome.</returns>
    public static CliCommandResult Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);

        if (args.Count == 0)
        {
            return new CliCommandResult { ShowHelp = true };
        }

        if (IsHelpFlag(args[0]))
        {
            return new CliCommandResult { ShowHelp = true };
        }

        string command = args[0];
        if (!string.Equals(command, "parse", StringComparison.OrdinalIgnoreCase))
        {
            return new CliCommandResult
            {
                ErrorMessage = $"Unknown command '{command}'. Expected 'parse' or '--help'.",
            };
        }

        string? inputFile = null;
        CliEngine engine = CliEngine.OpenSource;
        string? licensePath = null;
        var fontDirs = new List<string>();
        string? visionUrl = null;
        string? visionModel = null;
        string? visionKey = null;
        int? maxTokens = null;
        int? overlapTokens = null;
        string? outputDir = null;

        for (int i = 1; i < args.Count; i++)
        {
            string arg = args[i];

            if (IsHelpFlag(arg))
            {
                return new CliCommandResult { ShowHelp = true };
            }

            if (!arg.StartsWith('-'))
            {
                if (inputFile is not null)
                {
                    return new CliCommandResult
                    {
                        ErrorMessage = $"Unexpected positional argument '{arg}'. Only one <file> path is allowed.",
                    };
                }

                inputFile = arg;
                continue;
            }

            if (!TryReadOptionValue(args, ref i, out string optionName, out string? optionValue, out string? error))
            {
                return new CliCommandResult { ErrorMessage = error };
            }

            switch (optionName)
            {
                case "--engine":
                    if (string.Equals(optionValue, "opensource", StringComparison.OrdinalIgnoreCase))
                    {
                        engine = CliEngine.OpenSource;
                    }
                    else if (string.Equals(optionValue, "aspose", StringComparison.OrdinalIgnoreCase))
                    {
                        engine = CliEngine.Aspose;
                    }
                    else
                    {
                        return new CliCommandResult
                        {
                            ErrorMessage = $"Invalid --engine value '{optionValue}'. Expected 'opensource' or 'aspose'.",
                        };
                    }

                    break;

                case "--license":
                    licensePath = optionValue;
                    break;

                case "--font-dir":
                    fontDirs.Add(optionValue!);
                    break;

                case "--vision-url":
                    visionUrl = optionValue;
                    break;

                case "--vision-model":
                    visionModel = optionValue;
                    break;

                case "--vision-key":
                    visionKey = optionValue;
                    break;

                case "--max-tokens":
                    if (!int.TryParse(optionValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedMaxTokens) ||
                        parsedMaxTokens <= 0)
                    {
                        return new CliCommandResult
                        {
                            ErrorMessage = $"Invalid --max-tokens value '{optionValue}'. Expected a positive integer.",
                        };
                    }

                    maxTokens = parsedMaxTokens;
                    break;

                case "--overlap-tokens":
                    if (!int.TryParse(optionValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedOverlapTokens) ||
                        parsedOverlapTokens < 0)
                    {
                        return new CliCommandResult
                        {
                            ErrorMessage = $"Invalid --overlap-tokens value '{optionValue}'. Expected a non-negative integer.",
                        };
                    }

                    overlapTokens = parsedOverlapTokens;
                    break;

                case "--out":
                    outputDir = optionValue;
                    break;

                default:
                    return new CliCommandResult
                    {
                        ErrorMessage = $"Unknown option '{optionName}'. Use '--help' to view supported options.",
                    };
            }
        }

        if (string.IsNullOrWhiteSpace(inputFile))
        {
            return new CliCommandResult
            {
                ErrorMessage = "Missing required <file> argument. Usage: lectio parse <file> [options]",
            };
        }

        return new CliCommandResult
        {
            ParseOptions = new CliParseOptions
            {
                InputFilePath = inputFile,
                Engine = engine,
                LicensePath = licensePath,
                FontDirectories = fontDirs,
                VisionUrl = visionUrl,
                VisionModel = visionModel,
                VisionKey = visionKey,
                MaxTokens = maxTokens,
                OverlapTokens = overlapTokens,
                OutputDirectory = outputDir,
            },
        };
    }

    private static bool IsHelpFlag(string arg) =>
        string.Equals(arg, "--help", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(arg, "-h", StringComparison.OrdinalIgnoreCase);

    private static bool TryReadOptionValue(
        IReadOnlyList<string> args,
        ref int index,
        out string optionName,
        out string? optionValue,
        out string? error)
    {
        string raw = args[index];
        int equalsIndex = raw.IndexOf('=', StringComparison.Ordinal);
        if (equalsIndex > 0)
        {
            optionName = raw[..equalsIndex].ToLowerInvariant();
            optionValue = raw[(equalsIndex + 1)..];
            if (string.IsNullOrWhiteSpace(optionValue))
            {
                error = $"Option '{optionName}' requires a non-empty value.";
                return false;
            }

            error = null;
            return true;
        }

        optionName = raw.ToLowerInvariant();
        if (index + 1 >= args.Count)
        {
            optionValue = null;
            error = $"Option '{optionName}' requires a value.";
            return false;
        }

        optionValue = args[++index];
        if (string.IsNullOrWhiteSpace(optionValue))
        {
            error = $"Option '{optionName}' requires a non-empty value.";
            return false;
        }

        error = null;
        return true;
    }
}
