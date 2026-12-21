namespace Lectio.Abstractions;

/// <summary>
/// Identifies the processing stage reported by progress notifications and attached to <see cref="LectioException"/>.
/// </summary>
public enum LectioStage
{
    /// <summary>Reading and hashing the raw input stream.</summary>
    Reading = 0,

    /// <summary>Parsing the document, including optional vision enrichment.</summary>
    Parsing = 1,

    /// <summary>Splitting the parsed document into chunks.</summary>
    Chunking = 2,

    /// <summary>Generating embedding vectors.</summary>
    Embedding = 3,

    /// <summary>Writing vectors and document records to the configured stores.</summary>
    Indexing = 4,

    /// <summary>The operation finished successfully. Never reported after a failure or cancellation.</summary>
    Completed = 5,

    /// <summary>Searching the vector store. Used by <see cref="LectioException"/> only, never by progress notifications.</summary>
    Searching = 6,

    /// <summary>Deleting vectors or document records. Used by <see cref="LectioException"/> only, never by progress notifications.</summary>
    Deleting = 7,
}
