using Lectio.Abstractions;

namespace Lectio.Parsers.Aspose.Internal;

/// <summary>
/// Builds typed parser failures. Messages never include document content or the third-party exception message.
/// </summary>
internal static class ParseFailures
{
    public static LectioException PasswordProtected(string format, bool passwordSupplied, Exception? inner = null) =>
        new(
            LectioErrorCodes.PasswordProtected,
            passwordSupplied
                ? $"The {format} document is encrypted and the supplied password was rejected."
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

    /// <summary>
    /// Returns true when an exception raised while opening an in-memory copy should be reported as a damaged file.
    /// </summary>
    public static bool IsLoadFailure(Exception ex) => ex is not (OperationCanceledException or LectioException);
}
