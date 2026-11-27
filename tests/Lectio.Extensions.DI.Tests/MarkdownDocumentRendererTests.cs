using Lectio.Abstractions;
using Lectio.Extensions.DI;
using Xunit;

namespace Lectio.Extensions.DI.Tests;

public sealed class MarkdownDocumentRendererTests
{
    [Fact]
    public void Render_IncludesMetadataWarningsSectionsAllBlockTypesVisionAndNotes()
    {
        var doc = new ParsedDocument
        {
            FileName = "architecture-2026.pptx",
            FileExtension = ".pptx",
            DocumentKind = DocumentKind.PowerPoint,
            ParserName = "AsposePowerPointParser",
            Metadata = new Dictionary<string, string>
            {
                ["author"] = "Neil",
                ["slideCount"] = "2",
            },
            Warnings = ["Operating in Evaluation Mode."],
            Sections =
            [
                new DocumentSection
                {
                    Title = "系統架構",
                    SlideNumber = 1,
                    HeadingPath = ["系統架構"],
                    NeedsVisionFallback = true,
                    TextDensity = 0.0123,
                    VisionDescription = "Gateway -> Auth -> RAG Worker",
                    SpeakerNotes = "Highlight latency SLA.",
                    Blocks =
                    [
                        new HeadingBlock(1, "系統架構"),
                        new ParagraphBlock("核心元件如下："),
                        new ParagraphBlock("API Gateway", isListItem: true),
                        new CodeBlock("Console.WriteLine(\"Hello\");", "csharp"),
                        new TableBlock
                        {
                            Caption = "Service Ports",
                            Headers = ["Service", "Port"],
                            Rows = [["Gateway", "8080"]],
                            MarkdownRepresentation = "| Service | Port |\n| --- | --- |\n| Gateway | 8080 |",
                        },
                        new ImageBlock
                        {
                            Caption = "Topology",
                            AltText = "System diagram",
                            MimeType = "image/png",
                            RequiresVisionAnalysis = true,
                            VisionTaskType = VisionTaskType.SlideDiagramDescribe,
                            VisionDescription = "Three-tier microservices topology",
                        },
                    ],
                },
                new DocumentSection
                {
                    SheetName = "MergedSheet",
                    Blocks =
                    [
                        new TableBlock
                        {
                            HasMergedCells = true,
                            HtmlRepresentation = "<table><thead><tr><th colspan=\"2\">Q1</th></tr></thead><tbody><tr><td>A</td><td>10</td></tr></tbody></table>",
                        },
                    ],
                },
            ],
        };

        string markdown = MarkdownDocumentRenderer.Render(doc);

        Assert.Contains("# architecture-2026.pptx", markdown, StringComparison.Ordinal);
        Assert.Contains("## Metadata", markdown, StringComparison.Ordinal);
        Assert.Contains("- **author**: Neil", markdown, StringComparison.Ordinal);
        Assert.Contains("## Warnings", markdown, StringComparison.Ordinal);
        Assert.Contains("- Operating in Evaluation Mode.", markdown, StringComparison.Ordinal);
        Assert.Contains("## Section 1: 系統架構", markdown, StringComparison.Ordinal);
        Assert.Contains("Slide: 1", markdown, StringComparison.Ordinal);
        Assert.Contains("HeadingPath: 系統架構", markdown, StringComparison.Ordinal);
        Assert.Contains("- API Gateway", markdown, StringComparison.Ordinal);
        Assert.Contains("```csharp", markdown, StringComparison.Ordinal);
        Assert.Contains("| Gateway | 8080 |", markdown, StringComparison.Ordinal);
        Assert.Contains("**[Image]**", markdown, StringComparison.Ordinal);
        Assert.Contains("Three-tier microservices topology", markdown, StringComparison.Ordinal);
        Assert.Contains("### Vision Description", markdown, StringComparison.Ordinal);
        Assert.Contains("Gateway -> Auth -> RAG Worker", markdown, StringComparison.Ordinal);
        Assert.Contains("### Speaker Notes", markdown, StringComparison.Ordinal);
        Assert.Contains("Highlight latency SLA.", markdown, StringComparison.Ordinal);
        Assert.Contains("## Sheet: MergedSheet", markdown, StringComparison.Ordinal);
        Assert.Contains("<th colspan=\"2\">Q1</th>", markdown, StringComparison.Ordinal);
    }
}
