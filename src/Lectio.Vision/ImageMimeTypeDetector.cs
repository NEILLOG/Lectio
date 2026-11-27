using Lectio.Abstractions;

namespace Lectio.Vision;

internal static class ImageMimeTypeDetector
{
    private const string DefaultMimeType = "image/png";

    private static ReadOnlySpan<byte> PngSignature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    public static string ResolveMimeType(ReadOnlySpan<byte> imageBytes, VisionContext? context)
    {
        if (!string.IsNullOrWhiteSpace(context?.MimeType))
        {
            return context.MimeType.Trim();
        }

        return DetectFromMagicBytes(imageBytes);
    }

    public static string DetectFromMagicBytes(ReadOnlySpan<byte> bytes)
    {
        // PNG: 89 50 4E 47 0D 0A 1A 0A
        if (bytes.Length >= 8 && bytes[..8].SequenceEqual(PngSignature))
        {
            return "image/png";
        }

        // JPEG: FF D8 FF
        if (bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
        {
            return "image/jpeg";
        }

        // GIF: GIF87a / GIF89a
        if (bytes.Length >= 6 &&
            bytes[0] == (byte)'G' &&
            bytes[1] == (byte)'I' &&
            bytes[2] == (byte)'F' &&
            bytes[3] == (byte)'8' &&
            (bytes[4] == (byte)'7' || bytes[4] == (byte)'9') &&
            bytes[5] == (byte)'a')
        {
            return "image/gif";
        }

        // WebP: RIFF....WEBP
        if (bytes.Length >= 12 &&
            bytes[0] == (byte)'R' &&
            bytes[1] == (byte)'I' &&
            bytes[2] == (byte)'F' &&
            bytes[3] == (byte)'F' &&
            bytes[8] == (byte)'W' &&
            bytes[9] == (byte)'E' &&
            bytes[10] == (byte)'B' &&
            bytes[11] == (byte)'P')
        {
            return "image/webp";
        }

        // BMP: BM
        if (bytes.Length >= 2 && bytes[0] == (byte)'B' && bytes[1] == (byte)'M')
        {
            return "image/bmp";
        }

        return DefaultMimeType;
    }
}
