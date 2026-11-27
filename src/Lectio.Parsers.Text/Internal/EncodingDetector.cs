using System.Runtime.CompilerServices;
using System.Text;
using UtfUnknown;

namespace Lectio.Parsers.Text.Internal;

internal static class EncodingDetector
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private static readonly UTF8Encoding LenientUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: false);

#pragma warning disable CA2255 // Register code page encodings once when the parser assembly loads.
    [ModuleInitializer]
#pragma warning restore CA2255
    internal static void RegisterCodePages()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public static DecodedText Decode(byte[] bytes, Encoding? fallbackEncoding = null)
    {
        ArgumentNullException.ThrowIfNull(bytes);

        if (bytes.Length == 0)
        {
            return new DecodedText(string.Empty, LenientUtf8, HasBom: false, Warning: null);
        }

        if (TryDetectBom(bytes, out Encoding bomEncoding, out int preambleLength))
        {
            string decodedFromBom = bomEncoding.GetString(bytes, preambleLength, bytes.Length - preambleLength);
            return new DecodedText(NormalizeLineEndings(decodedFromBom), bomEncoding, HasBom: true, Warning: null);
        }

        if (!ContainsHighBytes(bytes))
        {
            string asciiText = LenientUtf8.GetString(bytes);
            return new DecodedText(NormalizeLineEndings(asciiText), LenientUtf8, HasBom: false, Warning: null);
        }

        bool isValidUtf8 = TryDecodeStrictUtf8(bytes, out string? utf8Text);
        DetectionResult detection = CharsetDetector.DetectFromBytes(bytes);
        DetectionDetail? best = detection.Detected;

        if (best?.Encoding is not null)
        {
            Encoding detectedEncoding = best.Encoding;

            if (detectedEncoding.CodePage == Encoding.UTF8.CodePage)
            {
                if (isValidUtf8 && utf8Text is not null)
                {
                    return new DecodedText(NormalizeLineEndings(utf8Text), LenientUtf8, HasBom: false, Warning: null);
                }

                Encoding? alternate = FindAlternateEncoding(detection.Details);
                if (alternate is not null)
                {
                    return new DecodedText(
                        NormalizeLineEndings(alternate.GetString(bytes)),
                        alternate,
                        HasBom: false,
                        Warning: null);
                }
            }
            else if (isValidUtf8 && utf8Text is not null && IsSingleByteWestern(detectedEncoding) && best.Confidence < 0.85f)
            {
                return new DecodedText(NormalizeLineEndings(utf8Text), LenientUtf8, HasBom: false, Warning: null);
            }
            else
            {
                return new DecodedText(
                    NormalizeLineEndings(detectedEncoding.GetString(bytes)),
                    detectedEncoding,
                    HasBom: false,
                    Warning: null);
            }
        }

        if (isValidUtf8 && utf8Text is not null)
        {
            return new DecodedText(NormalizeLineEndings(utf8Text), LenientUtf8, HasBom: false, Warning: null);
        }

        Encoding fallback = fallbackEncoding ?? LenientUtf8;
        string warning = $"Character encoding could not be confidently detected; fell back to '{fallback.WebName}'.";
        return new DecodedText(
            NormalizeLineEndings(fallback.GetString(bytes)),
            fallback,
            HasBom: false,
            Warning: warning);
    }

    private static bool TryDetectBom(byte[] bytes, out Encoding encoding, out int preambleLength)
    {
        if (bytes.Length >= 4)
        {
            if (bytes[0] == 0x00 && bytes[1] == 0x00 && bytes[2] == 0xFE && bytes[3] == 0xFF)
            {
                encoding = new UTF32Encoding(bigEndian: true, byteOrderMark: true);
                preambleLength = 4;
                return true;
            }

            if (bytes[0] == 0xFF && bytes[1] == 0xFE && bytes[2] == 0x00 && bytes[3] == 0x00)
            {
                encoding = Encoding.UTF32;
                preambleLength = 4;
                return true;
            }
        }

        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            encoding = LenientUtf8;
            preambleLength = 3;
            return true;
        }

        if (bytes.Length >= 2)
        {
            if (bytes[0] == 0xFF && bytes[1] == 0xFE)
            {
                encoding = Encoding.Unicode;
                preambleLength = 2;
                return true;
            }

            if (bytes[0] == 0xFE && bytes[1] == 0xFF)
            {
                encoding = Encoding.BigEndianUnicode;
                preambleLength = 2;
                return true;
            }
        }

        encoding = LenientUtf8;
        preambleLength = 0;
        return false;
    }

    private static bool ContainsHighBytes(ReadOnlySpan<byte> bytes)
    {
        for (int i = 0; i < bytes.Length; i++)
        {
            if (bytes[i] >= 0x80)
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryDecodeStrictUtf8(byte[] bytes, out string? decoded)
    {
        try
        {
            decoded = StrictUtf8.GetString(bytes);
            return true;
        }
        catch (DecoderFallbackException)
        {
            decoded = null;
            return false;
        }
    }

    private static Encoding? FindAlternateEncoding(IList<DetectionDetail>? details)
    {
        if (details is null)
        {
            return null;
        }

        foreach (DetectionDetail detail in details)
        {
            if (detail.Encoding is not null &&
                detail.Encoding.CodePage != Encoding.UTF8.CodePage &&
                detail.Encoding.CodePage != Encoding.ASCII.CodePage)
            {
                return detail.Encoding;
            }
        }

        return null;
    }

    private static bool IsSingleByteWestern(Encoding encoding) =>
        encoding.CodePage is 1252 or 28591 or 28605;

    private static string NormalizeLineEndings(string text)
    {
        if (!text.Contains('\r', StringComparison.Ordinal))
        {
            return text;
        }

        return text.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace("\r", "\n", StringComparison.Ordinal);
    }

    internal readonly record struct DecodedText(string Text, Encoding Encoding, bool HasBom, string? Warning);
}
