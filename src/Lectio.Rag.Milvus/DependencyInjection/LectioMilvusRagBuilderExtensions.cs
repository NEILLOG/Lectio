using Lectio.Rag;

using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.VectorData;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>
/// Fluent registration of the Milvus vector store for Lectio RAG pipelines.
/// </summary>
public static class LectioMilvusRagBuilderExtensions
{
    /// <summary>
    /// Registers or replaces <see cref="VectorStore"/> with a singleton <see cref="LectioMilvusVectorStore"/>.
    /// Options are validated when the store is first resolved; the connection is opened on first use.
    /// </summary>
    /// <param name="builder">The Lectio RAG builder.</param>
    /// <param name="configure">Callback configuring <see cref="MilvusVectorStoreOptions"/>.</param>
    /// <returns>The same <see cref="ILectioRagBuilder"/> for method chaining.</returns>
    public static ILectioRagBuilder UseMilvusVectorStore(
        this ILectioRagBuilder builder,
        Action<MilvusVectorStoreOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(configure);

        builder.Services.AddOptions<MilvusVectorStoreOptions>().Configure(configure);
        builder.Services.Replace(ServiceDescriptor.Singleton<VectorStore>(
            static sp => new LectioMilvusVectorStore(sp.GetRequiredService<IOptions<MilvusVectorStoreOptions>>())));
        return builder;
    }
}
