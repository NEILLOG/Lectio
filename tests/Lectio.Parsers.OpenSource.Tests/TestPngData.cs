namespace Lectio.Parsers.OpenSource.Tests;

internal static class TestPngData
{
    // Standard 1x1 pixel valid PNG image.
    public static byte[] OneByOnePng { get; } = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");

    public static void AssertPngHeader(ReadOnlyMemory<byte> bytes)
    {
        byte[] span = bytes.ToArray();
        Xunit.Assert.True(span.Length >= 8, $"Expected PNG bytes length >= 8, got {span.Length}.");
        Xunit.Assert.Equal(0x89, span[0]);
        Xunit.Assert.Equal(0x50, span[1]);
        Xunit.Assert.Equal(0x4E, span[2]);
        Xunit.Assert.Equal(0x47, span[3]);
    }
}
