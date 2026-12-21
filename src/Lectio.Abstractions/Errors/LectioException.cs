namespace Lectio.Abstractions;

/// <summary>
/// Typed failure raised by Lectio components. Callers should branch on <see cref="Code"/> and localize
/// messages themselves; <see cref="Exception.Message"/> is an English technical description that never
/// contains document content. Cancellation is always signalled by <see cref="OperationCanceledException"/>.
/// </summary>
public sealed class LectioException : Exception
{
    /// <summary>
    /// Initializes a new instance of <see cref="LectioException"/>.
    /// </summary>
    /// <param name="code">Stable error code from <see cref="LectioErrorCodes"/>.</param>
    /// <param name="message">English technical description without document content.</param>
    /// <param name="isTransient">Whether retrying the same operation later may succeed.</param>
    /// <param name="stage">Stage in which the failure occurred, when known.</param>
    /// <param name="innerException">Original exception, when available.</param>
    public LectioException(
        string code,
        string message,
        bool isTransient = false,
        LectioStage? stage = null,
        Exception? innerException = null)
        : base(message, innerException)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);

        Code = code;
        IsTransient = isTransient;
        Stage = stage;
    }

    /// <summary>
    /// Gets the stable error code; see <see cref="LectioErrorCodes"/>.
    /// </summary>
    public string Code { get; }

    /// <summary>
    /// Gets a value indicating whether retrying the same operation later may succeed.
    /// </summary>
    public bool IsTransient { get; }

    /// <summary>
    /// Gets the stage in which the failure occurred, when known.
    /// </summary>
    public LectioStage? Stage { get; }
}
