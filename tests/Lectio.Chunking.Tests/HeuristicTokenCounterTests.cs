using Lectio.Chunking;
using Xunit;

namespace Lectio.Chunking.Tests;

public sealed class HeuristicTokenCounterTests
{
    private readonly HeuristicTokenCounter _counter = new();

    [Fact]
    public void CountTokens_EmptyString_ReturnsZero()
    {
        Assert.Equal(0, _counter.CountTokens(string.Empty));
    }

    [Fact]
    public void CountTokens_Null_ThrowsArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() => _counter.CountTokens(null!));
    }

    [Fact]
    public void CountTokens_PureEnglish_EstimatesQuarterTokenPerChar()
    {
        string text = new('a', 40); // 40 * 0.25 = 10
        Assert.Equal(10, _counter.CountTokens(text));

        // Non-empty short text rounds up to at least 1
        Assert.Equal(1, _counter.CountTokens("hi"));
    }

    [Fact]
    public void CountTokens_PureChinese_EstimatesOneAndHalfTokensPerChar()
    {
        string text = "繁體中文測試文件"; // 8 chars * 1.5 = 12
        Assert.Equal(12, _counter.CountTokens(text));

        // Odd number of CJK chars: 3 * 1.5 = 4.5 -> Ceiling = 5
        Assert.Equal(5, _counter.CountTokens("資料庫"));
    }

    [Fact]
    public void CountTokens_MixedChineseAndEnglish_CombinesScriptWeights()
    {
        // "Hello" (5 * 0.25 = 1.25) + "世界" (2 * 1.5 = 3.0) = 4.25 -> Ceiling = 5
        Assert.Equal(5, _counter.CountTokens("Hello世界"));
    }
}
