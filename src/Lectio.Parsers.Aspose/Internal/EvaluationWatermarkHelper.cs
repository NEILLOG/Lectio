using System.Text.RegularExpressions;

namespace Lectio.Parsers.Aspose.Internal;

internal static partial class EvaluationWatermarkHelper
{
    public const string EvaluationModeWarningMessage =
        "Aspose is running in Evaluation Mode (no valid license applied). Output may contain evaluation watermarks or page/element limits.";

    private static readonly string[] EvaluationPrefixes =
    [
        "Evaluation Only. Created with Aspose.Words.",
        "Created with an evaluation copy of Aspose.Words.",
        "Evaluation Only. Created with Aspose.Cells",
        "Evaluation Only. Created with Aspose.PDF.",
        "Evaluation Only. Created with Aspose.Pdf.",
        "Evaluation only.\nCreated with Aspose.Slides",
        "Evaluation only.\r\nCreated with Aspose.Slides",
        "Created with Aspose.Slides for .NET",
    ];

    [GeneratedRegex(
        @"(?im)^[ \t]*(?:Evaluation Only\.\s*Created with Aspose\.(?:Words|Cells|PDF|Pdf|Slides)\b[^\r\n]*|Created with an evaluation copy of Aspose\.Words\.[^\r\n]*|Evaluation only\.\s*(?:\r?\n)?Created with Aspose\.Slides[^\r\n]*)[ \t]*(?:\r?\n)?",
        RegexOptions.CultureInvariant)]
    private static partial Regex WatermarkLineRegex();

    public static bool IsPureEvaluationWatermarkText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        string normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal).Trim();
        if (string.Equals(normalized, "Evaluation only.", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        foreach (string prefix in EvaluationPrefixes)
        {
            if (normalized.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return string.IsNullOrWhiteSpace(StripEvaluationWatermarkLines(normalized));
    }

    public static string StripEvaluationWatermarkLines(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        string cleaned = WatermarkLineRegex().Replace(text, string.Empty);
        return cleaned.Trim();
    }

    public static void AppendInitializationWarnings(
        AsposeLicenseBootstrapper bootstrapper,
        List<string> warnings)
    {
        foreach (string initWarning in bootstrapper.InitializationWarnings)
        {
            AddUniqueWarning(warnings, initWarning);
        }

        if (bootstrapper.IsEvaluationMode && bootstrapper.Options.IncludeEvaluationModeWarning)
        {
            AddUniqueWarning(warnings, EvaluationModeWarningMessage);
        }
    }

    public static void AddUniqueWarning(List<string> warnings, string warning)
    {
        if (!string.IsNullOrWhiteSpace(warning) &&
            !warnings.Contains(warning, StringComparer.Ordinal))
        {
            warnings.Add(warning);
        }
    }
}
