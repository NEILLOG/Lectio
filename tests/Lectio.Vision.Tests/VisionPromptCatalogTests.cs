using Lectio.Abstractions;

using Xunit;

namespace Lectio.Vision.Tests;

public sealed class VisionPromptCatalogTests
{
    [Theory]
    [InlineData(VisionTaskType.PdfPageToMarkdown, "<table>")]
    [InlineData(VisionTaskType.PdfPageToMarkdown, "LaTeX")]
    [InlineData(VisionTaskType.SlideDiagramDescribe, "流程圖")]
    [InlineData(VisionTaskType.ChartSummary, "橫軸")]
    [InlineData(VisionTaskType.GeneralImageOcr, "可見文字")]
    public void GetDefaultPrompt_ReturnsTraditionalChineseTaskInstructions(
        VisionTaskType taskType,
        string expectedKeyword)
    {
        string prompt = VisionPromptCatalog.GetDefaultPrompt(taskType);

        Assert.False(string.IsNullOrWhiteSpace(prompt));
        Assert.Contains(expectedKeyword, prompt, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildPrompt_IncludesAllNonEmptyVisionContextMetadata()
    {
        VisionContext context = new()
        {
            FileName = "architecture.pptx",
            PageNumber = 3,
            SlideNumber = 12,
            SheetName = "Q4 Revenue",
            HeadingPath = ["Chapter 2", "System Overview"],
            SurroundingText = "Figure 2.1 shows gateway routing.",
        };

        string prompt = VisionPromptCatalog.BuildPrompt(VisionTaskType.SlideDiagramDescribe, context);

        Assert.Contains("architecture.pptx", prompt, StringComparison.Ordinal);
        Assert.Contains("第 3 頁", prompt, StringComparison.Ordinal);
        Assert.Contains("第 12 張", prompt, StringComparison.Ordinal);
        Assert.Contains("Q4 Revenue", prompt, StringComparison.Ordinal);
        Assert.Contains("Chapter 2 > System Overview", prompt, StringComparison.Ordinal);
        Assert.Contains("Figure 2.1 shows gateway routing.", prompt, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildPrompt_CustomPromptsDictionaryOverridesDefault()
    {
        Dictionary<VisionTaskType, string> customPrompts = new()
        {
            [VisionTaskType.ChartSummary] = "Custom chart summary prompt from options.",
        };

        string prompt = VisionPromptCatalog.BuildPrompt(VisionTaskType.ChartSummary, customPrompts: customPrompts);

        Assert.Equal("Custom chart summary prompt from options.", prompt);
    }

    [Fact]
    public void BuildPrompt_ContextCustomPromptOverridesOptionsAndDefault()
    {
        Dictionary<VisionTaskType, string> customPrompts = new()
        {
            [VisionTaskType.GeneralImageOcr] = "Options level prompt.",
        };
        VisionContext context = new()
        {
            CustomPrompt = "Per-request override prompt.",
        };

        string prompt = VisionPromptCatalog.BuildPrompt(VisionTaskType.GeneralImageOcr, context, customPrompts);

        Assert.Equal("Per-request override prompt.", prompt);
    }
}
