namespace Lectio.Abstractions;

/// <summary>
/// Stable machine-readable codes carried by <see cref="LectioException.Code"/>.
/// Values are part of the public contract and never change between releases.
/// </summary>
public static class LectioErrorCodes
{
    /// <summary>No registered parser supports the file format.</summary>
    public const string UnsupportedFormat = "unsupported_format";

    /// <summary>The input exceeds the configured maximum file size.</summary>
    public const string FileTooLarge = "file_too_large";

    /// <summary>The file cannot be read without a password, or the supplied password is wrong.</summary>
    public const string PasswordProtected = "password_protected";

    /// <summary>The file is damaged or its content does not match its format.</summary>
    public const string CorruptedFile = "corrupted_file";

    /// <summary>The document yielded no indexable content.</summary>
    public const string EmptyContent = "empty_content";

    /// <summary>Parsing or chunking failed for a reason not covered by a more specific code.</summary>
    public const string ParseFailed = "parse_failed";

    /// <summary>The vision model failed and the document has no other usable content.</summary>
    public const string VisionUnavailable = "vision_unavailable";

    /// <summary>The embedding service could not be reached, timed out, throttled the request, or returned a server error.</summary>
    public const string EmbeddingUnavailable = "embedding_unavailable";

    /// <summary>The embedding service rejected the request or returned an invalid response.</summary>
    public const string EmbeddingFailed = "embedding_failed";

    /// <summary>The vector store could not be reached or timed out.</summary>
    public const string VectorStoreUnavailable = "vector_store_unavailable";

    /// <summary>The vector store rejected the operation (e.g. dimension mismatch or oversized field).</summary>
    public const string VectorStoreFailed = "vector_store_failed";

    /// <summary>The document store operation failed.</summary>
    public const string DocumentStoreFailed = "document_store_failed";
}
