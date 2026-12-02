using Lectio.Rag.Abstractions;
using Microsoft.Extensions.VectorData;

namespace Lectio.Rag;

/// <summary>
/// Configuration options controlling vector store collection naming and dynamic schema generation
/// for <see cref="LectioVectorRecord"/>.
/// </summary>
public sealed class LectioVectorStoreOptions
{
    /// <summary>
    /// Default vector collection name used when a request does not specify <see cref="IngestionRequest.CollectionName"/>
    /// or <see cref="RetrievalRequest.CollectionName"/>. Defaults to <c>"lectio_chunks"</c>.
    /// </summary>
    public string CollectionName { get; set; } = "lectio_chunks";

    /// <summary>
    /// Optional explicit embedding vector dimensions passed to <see cref="LectioVectorRecord.CreateCollectionDefinition"/>.
    /// When <see langword="null"/>, pipelines infer dimensions from embedding generator metadata or the generated embedding vector,
    /// falling back to <see cref="DefaultDynamicDimensions"/> when no vectors are available.
    /// </summary>
    public int? VectorDimensions { get; set; }

    /// <summary>
    /// Optional distance function name from <see cref="Microsoft.Extensions.VectorData.DistanceFunction"/>.
    /// </summary>
    public string? DistanceFunction { get; set; }

    /// <summary>
    /// Optional vector index kind name from <see cref="Microsoft.Extensions.VectorData.IndexKind"/>.
    /// </summary>
    public string? IndexKind { get; set; }

    /// <summary>
    /// Fallback vector dimensions used only when <see cref="VectorDimensions"/> is <see langword="null"/> and no embedding
    /// vector or generator metadata is available (e.g. deleting vectors for a zero-chunk operation). Defaults to <c>1536</c>.
    /// </summary>
    public int DefaultDynamicDimensions { get; set; } = 1536;

    internal void Validate()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(CollectionName);

        if (VectorDimensions is <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(VectorDimensions),
                VectorDimensions,
                "VectorDimensions must be positive when specified.");
        }

        if (DefaultDynamicDimensions <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(DefaultDynamicDimensions),
                DefaultDynamicDimensions,
                "DefaultDynamicDimensions must be positive.");
        }
    }
}
