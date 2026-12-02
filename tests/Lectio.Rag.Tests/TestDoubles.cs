using Lectio.Abstractions;
using Lectio.Rag.Abstractions;

using Microsoft.Extensions.AI;

namespace Lectio.Rag.Tests;

internal sealed class FakeLectioPipeline : ILectioPipeline
{
    private readonly Func<Stream, ParseRequest, PipelineOptions?, PipelineResult> _process;

    public FakeLectioPipeline(Func<Stream, ParseRequest, PipelineOptions?, PipelineResult> process)
    {
        _process = process;
    }

    public ParseRequest? LastRequest { get; private set; }

    public PipelineOptions? LastOptions { get; private set; }

    public Task<PipelineResult> ProcessAsync(
        Stream content,
        ParseRequest request,
        PipelineOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        LastRequest = request;
        LastOptions = options;
        return Task.FromResult(_process(content, request, options));
    }

    public Task<ParsedDocument> ParseOnlyAsync(
        Stream content,
        ParseRequest request,
        CancellationToken cancellationToken = default)
    {
        LastRequest = request;
        return Task.FromResult(_process(content, request, null).Document);
    }
}

internal sealed class FakeEmbeddingGenerator : IEmbeddingGenerator<string, Embedding<float>>
{
    private readonly Func<IReadOnlyList<string>, float[][]> _embedder;
    private readonly EmbeddingGeneratorMetadata? _metadata;
    private readonly long? _tokensPerItem;

    public FakeEmbeddingGenerator(
        Func<IReadOnlyList<string>, float[][]> embedder,
        int? metadataDimensions = null,
        long? tokensPerItem = 10)
    {
        _embedder = embedder;
        _tokensPerItem = tokensPerItem;
        _metadata = metadataDimensions.HasValue
            ? new EmbeddingGeneratorMetadata("fake", new Uri("http://localhost"), "fake-model", metadataDimensions)
            : null;
    }

    public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(
        IEnumerable<string> values,
        EmbeddingGenerationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        IReadOnlyList<string> inputs = values as IReadOnlyList<string> ?? [.. values];
        float[][] vectors = _embedder(inputs);

        GeneratedEmbeddings<Embedding<float>> output = new(vectors.Length);
        foreach (float[] vector in vectors)
        {
            output.Add(new Embedding<float>(vector));
        }

        if (_tokensPerItem.HasValue)
        {
            long total = inputs.Count * _tokensPerItem.Value;
            output.Usage = new UsageDetails
            {
                InputTokenCount = total,
                TotalTokenCount = total,
            };
        }

        return Task.FromResult(output);
    }

    public object? GetService(Type serviceType, object? serviceKey = null)
    {
        if (serviceKey is null && serviceType == typeof(EmbeddingGeneratorMetadata))
        {
            return _metadata;
        }

        return serviceType.IsInstanceOfType(this) ? this : null;
    }

    public void Dispose()
    {
    }
}

internal sealed class FakeReranker : IReranker
{
    private readonly Func<string, IReadOnlyList<RerankCandidate>, RerankOptions?, IReadOnlyList<RerankResult>> _rerank;

    public FakeReranker(
        Func<string, IReadOnlyList<RerankCandidate>, RerankOptions?, IReadOnlyList<RerankResult>> rerank)
    {
        _rerank = rerank;
    }

    public int LastCandidateCount { get; private set; }

    public IReadOnlyList<RerankCandidate>? LastCandidates { get; private set; }

    public Task<IReadOnlyList<RerankResult>> RerankAsync(
        string query,
        IReadOnlyList<RerankCandidate> candidates,
        RerankOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        LastCandidateCount = candidates.Count;
        LastCandidates = candidates;
        return Task.FromResult(_rerank(query, candidates, options));
    }
}
