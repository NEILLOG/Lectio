using Microsoft.Extensions.DependencyInjection;

namespace Lectio.Rag;

/// <summary>
/// Fluent builder for configuring Lectio RAG vector stores, document metadata stores,
/// embedding generators, and semantic rerankers.
/// </summary>
public interface ILectioRagBuilder
{
    /// <summary>
    /// Gets the underlying <see cref="IServiceCollection"/> where Lectio RAG services are registered.
    /// </summary>
    IServiceCollection Services { get; }
}

/// <summary>
/// Default implementation of <see cref="ILectioRagBuilder"/>.
/// </summary>
public sealed class LectioRagBuilder : ILectioRagBuilder
{
    /// <summary>
    /// Initializes a new instance of <see cref="LectioRagBuilder"/>.
    /// </summary>
    /// <param name="services">The target <see cref="IServiceCollection"/>.</param>
    public LectioRagBuilder(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        Services = services;
    }

    /// <inheritdoc />
    public IServiceCollection Services { get; }
}
