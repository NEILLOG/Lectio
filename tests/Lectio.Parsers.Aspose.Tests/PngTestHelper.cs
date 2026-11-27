using SkiaSharp;
using Xunit;

namespace Lectio.Parsers.Aspose.Tests;

internal static class PngTestHelper
{
    private static readonly byte[] PngMagicHeader = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    public static void AssertValidPng(ReadOnlyMemory<byte> imageBytes)
    {
        byte[] bytes = imageBytes.ToArray();
        Assert.True(bytes.Length > PngMagicHeader.Length + 16, $"Expected non-trivial PNG bytes, got {bytes.Length} bytes.");
        for (int i = 0; i < PngMagicHeader.Length; i++)
        {
            Assert.Equal(PngMagicHeader[i], bytes[i]);
        }
    }

    public static byte[] CreateSamplePng(int width = 120, int height = 80, string label = "Lectio")
    {
        using var bitmap = new SKBitmap(width, height);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.White);

        using var fillPaint = new SKPaint
        {
            Color = SKColors.SteelBlue,
            IsAntialias = true,
        };
        canvas.DrawRect(new SKRect(8, 8, width - 8, height - 8), fillPaint);

        using var textPaint = new SKPaint
        {
            Color = SKColors.White,
            IsAntialias = true,
        };
        using var font = new SKFont(SKTypeface.Default, 16);
        canvas.DrawText(label, 16, height / 2f, SKTextAlign.Left, font, textPaint);

        using SKImage image = SKImage.FromBitmap(bitmap);
        using SKData data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }
}
