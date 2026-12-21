using System.Text;
using Lectio.Abstractions;
using Xunit;

namespace Lectio.Parsers.Text.Tests;

public sealed class PlainTextParserTests
{
    static PlainTextParserTests()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    [Fact]
    public async Task ParseAsync_Big5TraditionalChineseWithoutBom_DetectsBig5AndDecodesAccurately()
    {
        const string expectedText =
            "繁體中文技術文件測試內容。\n\n" +
            "本系統支援企業內部知識庫文件解析、表格結構保留與自動編碼偵測，確保在無 BOM 的 Big5 純文字檔案中不會產生亂碼。";

        Encoding big5 = Encoding.GetEncoding(950);
        byte[] bytes = big5.GetBytes(expectedText);

        var parser = new PlainTextParser();
        using var stream = new MemoryStream(bytes);
        var request = new ParseRequest("legacy-notes.txt")
        {
            Metadata = new Dictionary<string, string> { ["department"] = "engineering" },
        };

        ParsedDocument doc = await parser.ParseAsync(stream, request);

        Assert.Equal(DocumentKind.Text, doc.DocumentKind);
        Assert.Equal(".txt", doc.FileExtension);
        Assert.Equal(nameof(PlainTextParser), doc.ParserName);
        Assert.Equal("big5", doc.Metadata["encoding"], ignoreCase: true);
        Assert.Equal("false", doc.Metadata["hasBom"]);
        Assert.Equal("engineering", doc.Metadata["department"]);

        DocumentSection section = Assert.Single(doc.Sections);
        Assert.Equal(2, section.Blocks.Count);

        ParagraphBlock p1 = Assert.IsType<ParagraphBlock>(section.Blocks[0]);
        ParagraphBlock p2 = Assert.IsType<ParagraphBlock>(section.Blocks[1]);
        Assert.Equal("繁體中文技術文件測試內容。", p1.Text);
        Assert.Contains("確保在無 BOM 的 Big5 純文字檔案中不會產生亂碼。", p2.Text);
    }

    [Fact]
    public async Task ParseAsync_Utf8WithBom_StripsBomAndRecordsMetadata()
    {
        const string content = "第一段文字內容。\n\n第二段文字內容。";
        byte[] preamble = Encoding.UTF8.GetPreamble();
        byte[] body = Encoding.UTF8.GetBytes(content);
        byte[] bytes = [.. preamble, .. body];

        var parser = new PlainTextParser();
        using var stream = new MemoryStream(bytes);

        ParsedDocument doc = await parser.ParseAsync(stream, new ParseRequest("readme.log"));

        Assert.Equal("true", doc.Metadata["hasBom"]);
        DocumentSection section = Assert.Single(doc.Sections);
        ParagraphBlock p1 = Assert.IsType<ParagraphBlock>(section.Blocks[0]);
        Assert.Equal("第一段文字內容。", p1.Text);
        Assert.DoesNotContain('\uFEFF', p1.Text);
    }

    [Fact]
    public async Task ParseAsync_MarkdownNestedHeadingsAndCodeBlocks_BuildsHeadingPathsAndIgnoresCodeComments()
    {
        const string markdown = """
            前言說明段落。

            # 系統架構
            系統總覽介紹。

            ## 解析模組
            支援多格式解析：
            - Word 文件
            - PDF 文件
            1. 先偵測格式

            ### 文字解析器
            ```python
            # This comment inside code block must NOT become a heading
            def parse(text: str) -> list[str]:
                return text.splitlines()
            ```

            ## 切片策略
            | 格式 | 策略 |
            | --- | --- |
            | Markdown | 依標題路徑切分 |
            | CSV | 注入表頭列 |
            """;

        var parser = new PlainTextParser();
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(markdown));

        ParsedDocument doc = await parser.ParseAsync(stream, new ParseRequest("architecture.md"));

        Assert.Equal(DocumentKind.Text, doc.DocumentKind);
        Assert.Equal(".md", doc.FileExtension);
        Assert.Equal(5, doc.Sections.Count);

        // Section 0: Preamble
        Assert.Null(doc.Sections[0].Title);
        Assert.Empty(doc.Sections[0].HeadingPath);
        ParagraphBlock preamble = Assert.IsType<ParagraphBlock>(Assert.Single(doc.Sections[0].Blocks));
        Assert.Equal("前言說明段落。", preamble.Text);

        // Section 1: # 系統架構
        Assert.Equal("系統架構", doc.Sections[1].Title);
        Assert.Equal(["系統架構"], doc.Sections[1].HeadingPath);
        Assert.IsType<HeadingBlock>(doc.Sections[1].Blocks[0]);
        Assert.IsType<ParagraphBlock>(doc.Sections[1].Blocks[1]);

        // Section 2: ## 解析模組
        Assert.Equal("解析模組", doc.Sections[2].Title);
        Assert.Equal(["系統架構", "解析模組"], doc.Sections[2].HeadingPath);
        Assert.Equal(5, doc.Sections[2].Blocks.Count);
        Assert.True(Assert.IsType<ParagraphBlock>(doc.Sections[2].Blocks[2]).IsListItem);
        Assert.True(Assert.IsType<ParagraphBlock>(doc.Sections[2].Blocks[3]).IsListItem);
        Assert.True(Assert.IsType<ParagraphBlock>(doc.Sections[2].Blocks[4]).IsListItem);

        // Section 3: ### 文字解析器 with Python fenced code block
        Assert.Equal("文字解析器", doc.Sections[3].Title);
        Assert.Equal(["系統架構", "解析模組", "文字解析器"], doc.Sections[3].HeadingPath);
        CodeBlock code = Assert.IsType<CodeBlock>(doc.Sections[3].Blocks[1]);
        Assert.Equal("python", code.Language);
        Assert.Contains("# This comment inside code block must NOT become a heading", code.Code);

        // Section 4: ## 切片策略 (level popped back from H3 to H2)
        Assert.Equal("切片策略", doc.Sections[4].Title);
        Assert.Equal(["系統架構", "切片策略"], doc.Sections[4].HeadingPath);
        TableBlock table = Assert.IsType<TableBlock>(doc.Sections[4].Blocks[1]);
        Assert.Equal(["格式", "策略"], table.Headers);
        Assert.Equal(2, table.Rows.Count);
        Assert.Equal("注入表頭列", table.Rows[1][1]);
    }

    [Theory]
    [InlineData(".json", "json", "{\"name\":\"lectio\"}")]
    [InlineData(".xml", "xml", "<root><item>1</item></root>")]
    [InlineData(".yaml", "yaml", "service:\n  port: 8080")]
    [InlineData(".yml", "yaml", "enabled: true")]
    [InlineData(".cs", "csharp", "public sealed class Demo { }")]
    [InlineData(".py", "python", "print('hello')")]
    [InlineData(".ts", "typescript", "const x: number = 42;")]
    [InlineData(".js", "javascript", "export const y = 1;")]
    [InlineData(".sql", "sql", "SELECT * FROM documents;")]
    public async Task ParseAsync_CodeAndConfigFiles_EmitsCodeBlockWithLanguageTag(
        string extension,
        string expectedLanguage,
        string sourceCode)
    {
        var parser = new PlainTextParser();
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(sourceCode));

        ParsedDocument doc = await parser.ParseAsync(stream, new ParseRequest($"sample{extension}"));

        Assert.Equal(DocumentKind.Text, doc.DocumentKind);
        Assert.Equal(extension, doc.FileExtension);
        DocumentSection section = Assert.Single(doc.Sections);
        CodeBlock block = Assert.IsType<CodeBlock>(Assert.Single(section.Blocks));
        Assert.Equal(expectedLanguage, block.Language);
        Assert.Equal(sourceCode, block.Code);
    }

    [Fact]
    public async Task ParseAsync_ExceedsMaxFileSizeLimit_ThrowsFileTooLarge()
    {
        byte[] payload = Encoding.UTF8.GetBytes(new string('A', 256));
        var parser = new PlainTextParser(new TextParserOptions { MaxFileSizeBytes = 1024 });

        using var seekableStream = new MemoryStream(payload);
        var request = new ParseRequest("oversize.txt") { MaxFileSizeBytes = 100 };

        LectioException seekableError = await Assert.ThrowsAsync<LectioException>(() => parser.ParseAsync(seekableStream, request));
        Assert.Equal(LectioErrorCodes.FileTooLarge, seekableError.Code);
        Assert.Equal(LectioStage.Reading, seekableError.Stage);

        using var nonSeekableStream = new NonSeekableMemoryStream(payload);
        LectioException nonSeekableError = await Assert.ThrowsAsync<LectioException>(() => parser.ParseAsync(nonSeekableStream, request));
        Assert.Equal(LectioErrorCodes.FileTooLarge, nonSeekableError.Code);
    }

    [Fact]
    public async Task ParseAsync_CallerStreamFailure_PropagatesIoExceptionWithoutClassifyingAsCorrupted()
    {
        var parser = new PlainTextParser();
        using var stream = new FailingStream();

        await Assert.ThrowsAsync<IOException>(() => parser.ParseAsync(stream, new ParseRequest("notes.txt")));
    }

    private sealed class FailingStream : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new IOException("connection reset");

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            throw new IOException("connection reset");

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public void SupportedExtensions_ContainsExpectedTextMarkdownAndCodeExtensions()
    {
        var parser = new PlainTextParser();
        string[] expected =
        [
            ".txt", ".md", ".markdown", ".json", ".xml", ".yaml", ".yml",
            ".log", ".cs", ".py", ".ts", ".js", ".sql",
        ];

        Assert.Equal(expected, parser.SupportedExtensions);
    }

    private sealed class NonSeekableMemoryStream(byte[] buffer) : MemoryStream(buffer)
    {
        public override bool CanSeek => false;
    }
}
