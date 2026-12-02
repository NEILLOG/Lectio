using System.Globalization;
using ModelContextProtocol;

namespace Lectio.McpServer;

/// <summary>
/// Parsed CLI and environment configuration for the standalone <c>lectio-mcp</c> stdio MCP server.
/// </summary>
public sealed record McpServerCliOptions
{
    /// <summary>
    /// Current semantic version string reported by <c>--version</c> and MCP server info.
    /// </summary>
    public const string ServerVersion = "0.1.0";

    /// <summary>
    /// Default maximum input file size in megabytes.
    /// </summary>
    public const int DefaultMaxFileSizeMb = 50;

    /// <summary>
    /// Maximum allowed value for <c>--max-file-size-mb</c> (10 GB) to prevent integer overflow.
    /// </summary>
    public const int MaxAllowedFileSizeMb = 10240;

    /// <summary>
    /// Normalized allowed root directories; empty means any locally accessible file may be read.
    /// </summary>
    public IReadOnlyList<string> AllowedDirectories { get; init; } = [];

    /// <summary>
    /// Optional OpenAI-compatible VLM endpoint URL.
    /// </summary>
    public string? VisionUrl { get; init; }

    /// <summary>
    /// Optional VLM model identifier.
    /// </summary>
    public string? VisionModel { get; init; }

    /// <summary>
    /// Optional VLM bearer API key.
    /// </summary>
    public string? VisionKey { get; init; }

    /// <summary>
    /// Maximum allowed file size in megabytes. Defaults to <c>50</c>.
    /// </summary>
    public int MaxFileSizeMb { get; init; } = DefaultMaxFileSizeMb;

    /// <summary>
    /// Maximum allowed file size in bytes.
    /// </summary>
    public long MaxFileSizeBytes => (long)MaxFileSizeMb * 1024L * 1024L;

    /// <summary>
    /// Indicates whether a vision endpoint is configured.
    /// </summary>
    public bool HasVisionConfigured => !string.IsNullOrWhiteSpace(VisionUrl);

    /// <summary>
    /// Indicates whether usage help should be printed and the process should exit with <c>0</c>.
    /// </summary>
    public bool ShowHelp { get; init; }

    /// <summary>
    /// Indicates whether the version string should be printed and the process should exit with <c>0</c>.
    /// </summary>
    public bool ShowVersion { get; init; }

    /// <summary>
    /// Validation error message when CLI parsing fails.
    /// </summary>
    public string? ErrorMessage { get; init; }

    /// <summary>
    /// Concise CLI usage and MCP client configuration examples displayed by <c>--help</c>.
    /// </summary>
    public const string HelpText =
        """
        lectio-mcp v0.1.0 - Pure Open-Source Local Document Parsing MCP Server (stdio)

        Usage:
          lectio-mcp [options]
          lectio-mcp --help | -h | --version

        Options:
          --allowed-dir <dir>       Restrict readable files to this directory (repeatable; also reads LECTIO_MCP_ALLOWED_DIRS)
          --vision-url <url>        OpenAI-compatible VLM endpoint URL (or LECTIO_VISION_ENDPOINT)
          --vision-model <model>    Vision model name (or LECTIO_VISION_MODEL, default: gpt-4o-mini)
          --vision-key <key>        Vision API bearer key (or LECTIO_VISION_API_KEY)
          --max-file-size-mb <n>    Maximum file size in MB (default: 50)
          -h, --help                Show help and MCP client JSON configuration examples
          --version                 Show version information

        Example MCP Client Configuration (Claude Desktop / Cursor / Antigravity):
        {
          "mcpServers": {
            "lectio-local": {
              "command": "lectio-mcp.exe",
              "args": [
                "--allowed-dir", "C:\\Users\\you\\Documents",
                "--max-file-size-mb", "50"
              ],
              "env": {
                "LECTIO_VISION_ENDPOINT": "http://localhost:8000/v1",
                "LECTIO_VISION_MODEL": "gpt-4o-mini"
              }
            }
          }
        }
        """;

    /// <summary>
    /// Version output string displayed by <c>--version</c>.
    /// </summary>
    public const string VersionText = $"lectio-mcp {ServerVersion} (opensource)";

    /// <summary>
    /// Parses CLI arguments and environment variables into <see cref="McpServerCliOptions"/>.
    /// </summary>
    /// <param name="args">Command-line arguments passed to the process.</param>
    /// <param name="getEnvironmentVariable">Optional environment variable lookup delegate (defaults to <see cref="Environment.GetEnvironmentVariable(string)"/>).</param>
    /// <returns>The parsed <see cref="McpServerCliOptions"/> instance.</returns>
    public static McpServerCliOptions Parse(
        IReadOnlyList<string> args,
        Func<string, string?>? getEnvironmentVariable = null)
    {
        ArgumentNullException.ThrowIfNull(args);
        getEnvironmentVariable ??= Environment.GetEnvironmentVariable;

        var allowedDirs = new List<string>();
        AddAllowedDirsFromEnv(allowedDirs, getEnvironmentVariable("LECTIO_MCP_ALLOWED_DIRS"));

        string? visionUrl = NormalizeOptional(getEnvironmentVariable("LECTIO_VISION_ENDPOINT"));
        string? visionModel = NormalizeOptional(getEnvironmentVariable("LECTIO_VISION_MODEL"));
        string? visionKey = NormalizeOptional(getEnvironmentVariable("LECTIO_VISION_API_KEY"));
        int maxFileSizeMb = DefaultMaxFileSizeMb;

        for (int i = 0; i < args.Count; i++)
        {
            string arg = args[i];

            if (string.Equals(arg, "--help", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(arg, "-h", StringComparison.OrdinalIgnoreCase))
            {
                return new McpServerCliOptions { ShowHelp = true };
            }

            if (string.Equals(arg, "--version", StringComparison.OrdinalIgnoreCase))
            {
                return new McpServerCliOptions { ShowVersion = true };
            }

            if (!arg.StartsWith('-'))
            {
                return new McpServerCliOptions
                {
                    ErrorMessage = $"Unexpected positional argument '{arg}'. Run 'lectio-mcp --help' for usage.",
                };
            }

            if (!TryReadOptionValue(args, ref i, out string optionName, out string? optionValue, out string? error))
            {
                return new McpServerCliOptions { ErrorMessage = error };
            }

            switch (optionName)
            {
                case "--allowed-dir":
                    AddNormalizedAllowedDir(allowedDirs, optionValue!);
                    break;

                case "--vision-url":
                    visionUrl = optionValue!.Trim();
                    break;

                case "--vision-model":
                    visionModel = optionValue!.Trim();
                    break;

                case "--vision-key":
                    visionKey = optionValue!.Trim();
                    break;

                case "--max-file-size-mb":
                    if (!int.TryParse(optionValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedMb) ||
                        parsedMb < 1 ||
                        parsedMb > MaxAllowedFileSizeMb)
                    {
                        return new McpServerCliOptions
                        {
                            ErrorMessage = $"Invalid --max-file-size-mb value '{optionValue}'. Expected an integer between 1 and {MaxAllowedFileSizeMb}.",
                        };
                    }

                    maxFileSizeMb = parsedMb;
                    break;

                default:
                    return new McpServerCliOptions
                    {
                        ErrorMessage = $"Unknown option '{optionName}'. Run 'lectio-mcp --help' for supported options.",
                    };
            }
        }

        if (!string.IsNullOrWhiteSpace(visionUrl) &&
            (!Uri.TryCreate(visionUrl, UriKind.Absolute, out Uri? parsedUri) ||
             (parsedUri.Scheme != Uri.UriSchemeHttp && parsedUri.Scheme != Uri.UriSchemeHttps)))
        {
            return new McpServerCliOptions
            {
                ErrorMessage = $"Invalid vision endpoint URL '{visionUrl}'. Expected an absolute HTTP or HTTPS URI.",
            };
        }

        return new McpServerCliOptions
        {
            AllowedDirectories = allowedDirs,
            VisionUrl = visionUrl,
            VisionModel = visionModel,
            VisionKey = visionKey,
            MaxFileSizeMb = maxFileSizeMb,
        };
    }

    /// <summary>
    /// Resolves <paramref name="filePath"/> to a canonical full path, enforces <see cref="AllowedDirectories"/>
    /// against path traversal, and verifies the file exists.
    /// </summary>
    /// <param name="filePath">Input file path provided by the MCP caller.</param>
    /// <returns>The validated canonical full path.</returns>
    /// <exception cref="McpException">
    /// Thrown when <paramref name="filePath"/> is blank, outside <see cref="AllowedDirectories"/>, or does not exist.
    /// </exception>
    public string ValidateAndResolveFilePath(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            throw new McpException("filePath parameter must not be empty or whitespace.");
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(filePath.Trim());
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new McpException($"Invalid file path '{filePath}': {ex.Message}", ex);
        }

        if (AllowedDirectories.Count > 0 && !IsWithinAllowedDirectories(fullPath))
        {
            throw new McpException(
                $"Access denied: '{fullPath}' is outside the configured allowed directories.");
        }

        if (!File.Exists(fullPath))
        {
            throw new McpException($"File not found: '{fullPath}'.");
        }

        return fullPath;
    }

    /// <summary>
    /// Checks whether a canonical full path falls inside at least one entry of <see cref="AllowedDirectories"/>.
    /// </summary>
    /// <param name="canonicalFilePath">A full path already normalized via <see cref="Path.GetFullPath(string)"/>.</param>
    /// <returns><see langword="true"/> if allowed; otherwise <see langword="false"/>.</returns>
    public bool IsWithinAllowedDirectories(string canonicalFilePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(canonicalFilePath);

        if (AllowedDirectories.Count == 0)
        {
            return true;
        }

        StringComparison comparison = OperatingSystem.IsLinux()
            ? StringComparison.Ordinal
            : StringComparison.OrdinalIgnoreCase;

        foreach (string allowedDir in AllowedDirectories)
        {
            string normalizedDir = Path.GetFullPath(allowedDir);
            string prefix = normalizedDir.EndsWith(Path.DirectorySeparatorChar)
                ? normalizedDir
                : normalizedDir + Path.DirectorySeparatorChar;

            if (canonicalFilePath.StartsWith(prefix, comparison))
            {
                return true;
            }
        }

        return false;
    }

    private static void AddAllowedDirsFromEnv(List<string> target, string? envValue)
    {
        if (string.IsNullOrWhiteSpace(envValue))
        {
            return;
        }

        string[] segments = envValue.Split(
            Path.PathSeparator,
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        foreach (string segment in segments)
        {
            AddNormalizedAllowedDir(target, segment);
        }
    }

    private static void AddNormalizedAllowedDir(List<string> target, string rawDir)
    {
        string trimmed = rawDir.Trim();
        if (trimmed.Length == 0)
        {
            return;
        }

        string fullDir = Path.GetFullPath(trimmed);
        // Preserve root paths ("/" or "C:\") while trimming trailing separators on normal folders.
        string? root = Path.GetPathRoot(fullDir);
        if (!string.Equals(fullDir, root, StringComparison.Ordinal))
        {
            fullDir = Path.TrimEndingDirectorySeparator(fullDir);
        }

        StringComparer comparer = OperatingSystem.IsLinux()
            ? StringComparer.Ordinal
            : StringComparer.OrdinalIgnoreCase;

        if (!target.Contains(fullDir, comparer))
        {
            target.Add(fullDir);
        }
    }

    private static string? NormalizeOptional(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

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
