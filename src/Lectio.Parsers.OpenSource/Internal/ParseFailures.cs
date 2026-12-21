using Lectio.Abstractions;

namespace Lectio.Parsers.OpenSource.Internal;

/// <summary>
/// Builds typed parser failures. Messages never include document content or the third-party exception message.
/// </summary>
internal static class ParseFailures
{
    // OLE compound file header; password-protected OOXML packages are stored in this container.
    private static ReadOnlySpan<byte> CompoundFileSignature => [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1];

    public static bool IsCompoundFile(ReadOnlySpan<byte> content) => content.StartsWith(CompoundFileSignature);

    public static LectioException PasswordProtected(string format, bool passwordSupplied, Exception? inner = null) =>
        new(
            LectioErrorCodes.PasswordProtected,
            passwordSupplied
                ? $"The {format} document is encrypted and the supplied password was rejected or decryption is not supported by this parser."
                : $"The {format} document is encrypted and requires a password.",
            isTransient: false,
            stage: LectioStage.Parsing,
            innerException: inner);

    public static LectioException Corrupted(string format, Exception? inner = null) =>
        new(
            LectioErrorCodes.CorruptedFile,
            $"The {format} document is damaged or its content does not match the file format.",
            isTransient: false,
            stage: LectioStage.Parsing,
            innerException: inner);
}

internal static class OpenXmlFailureClassifier
{
    /// <summary>
    /// Returns true for exceptions the Open XML SDK, System.IO.Packaging and XML readers raise for damaged in-memory packages.
    /// </summary>
    public static bool IsDamagedPackage(Exception ex) =>
        ex is System.IO.FileFormatException
            or InvalidDataException
            or DocumentFormat.OpenXml.Packaging.OpenXmlPackageException
            or System.Xml.XmlException;
}
