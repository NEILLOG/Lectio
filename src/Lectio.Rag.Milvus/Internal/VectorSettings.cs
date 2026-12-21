using Microsoft.Extensions.VectorData;

using Milvus.Client;

namespace Lectio.Rag;

/// <summary>Maps MEVD distance and index names to Milvus, and Milvus raw scores back to MEVD semantics.</summary>
internal sealed record VectorSettings(
    string DistanceFunction,
    SimilarityMetricType Metric,
    bool HigherIsBetter,
    IndexType Index)
{
    public static VectorSettings Resolve(string distanceFunction, string indexKind)
    {
        (SimilarityMetricType metric, bool higherIsBetter) = distanceFunction switch
        {
            Microsoft.Extensions.VectorData.DistanceFunction.CosineSimilarity => (SimilarityMetricType.Cosine, true),
            Microsoft.Extensions.VectorData.DistanceFunction.CosineDistance => (SimilarityMetricType.Cosine, false),
            Microsoft.Extensions.VectorData.DistanceFunction.DotProductSimilarity => (SimilarityMetricType.Ip, true),
            Microsoft.Extensions.VectorData.DistanceFunction.NegativeDotProductSimilarity => (SimilarityMetricType.Ip, false),
            Microsoft.Extensions.VectorData.DistanceFunction.EuclideanDistance => (SimilarityMetricType.L2, false),
            Microsoft.Extensions.VectorData.DistanceFunction.EuclideanSquaredDistance => (SimilarityMetricType.L2, false),
            _ => throw new NotSupportedException($"Distance function '{distanceFunction}' is not supported by the Milvus vector store."),
        };

        IndexType index = indexKind switch
        {
            IndexKind.Hnsw => IndexType.Hnsw,
            IndexKind.Flat => IndexType.Flat,
            _ => throw new NotSupportedException($"Index kind '{indexKind}' is not supported by the Milvus vector store."),
        };

        return new VectorSettings(distanceFunction, metric, higherIsBetter, index);
    }

    /// <summary>Milvus reports cosine similarity, inner product, and squared L2; everything else is derived.</summary>
    public double ToScore(float raw) => DistanceFunction switch
    {
        Microsoft.Extensions.VectorData.DistanceFunction.CosineDistance => 1d - raw,
        Microsoft.Extensions.VectorData.DistanceFunction.NegativeDotProductSimilarity => -(double)raw,
        Microsoft.Extensions.VectorData.DistanceFunction.EuclideanDistance => Math.Sqrt(Math.Max(0d, raw)),
        _ => raw,
    };

    public bool PassesThreshold(double score, double threshold) =>
        HigherIsBetter ? score >= threshold : score <= threshold;
}
