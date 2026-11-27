using System.Diagnostics.CodeAnalysis;

namespace Lectio.Abstractions;

/// <summary>
/// Represents the output produced by an <see cref="IVisionExtractor"/> invocation.
/// </summary>
public sealed record VisionResult
{
    /// <summary>
    /// Initializes a new instance of <see cref="VisionResult"/>.
    /// </summary>
    public VisionResult()
    {
    }

    /// <summary>
    /// Initializes a new instance of <see cref="VisionResult"/> with extracted content and task type.
    /// </summary>
    /// <param name="content">Extracted Markdown, OCR text, or visual description.</param>
    /// <param name="taskType">The vision task type executed.</param>
    [SetsRequiredMembers]
    public VisionResult(string content, VisionTaskType taskType = VisionTaskType.GeneralImageOcr)
    {
        ArgumentNullException.ThrowIfNull(content);

        Content = content;
        TaskType = taskType;
    }

    /// <summary>
    /// Extracted Markdown, OCR text, or semantic visual description returned by the vision model.
    /// </summary>
    public required string Content { get; init; }

    /// <summary>
    /// The <see cref="VisionTaskType"/> performed to produce this result.
    /// </summary>
    public VisionTaskType TaskType { get; init; }

    /// <summary>
    /// Identifier of the vision model that generated this output, if reported by the backend.
    /// </summary>
    public string? Model { get; init; }

    /// <summary>
    /// Prompt token count reported by the vision model provider, if available.
    /// </summary>
    public int? PromptTokens { get; init; }

    /// <summary>
    /// Completion token count reported by the vision model provider, if available.
    /// </summary>
    public int? CompletionTokens { get; init; }

    /// <summary>
    /// Non-fatal warnings encountered during vision extraction (e.g. response truncation).
    /// </summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];
}
