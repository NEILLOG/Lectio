using Lectio.Rag;
using Lectio.Rag.Abstractions;

using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.VectorData;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>
/// Fluent dependency injection registration extensions for Lectio RAG pipelines,
/// OpenAI-compatible embeddings, HTTP reranking, and in-memory or custom stores.
/// </summary>
public static class LectioRagServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="IIngestionPipeline"/> (<see cref="LectioIngestionPipeline"/>) and
    /// <see cref="IRetrievalPipeline"/> (<see cref="LectioRetrievalPipeline"/>) along with
    /// <see cref="LectioVectorStoreOptions"/> using <c>TryAdd</c> semantics and returns an
    /// <see cref="ILectioRagBuilder"/> for fluent configuration.
    /// </summary>
    /// <param name="services">The target service collection.</param>
    /// <param name="configureVectorStore">Optional callback to configure <see cref="LectioVectorStoreOptions"/>.</param>
    /// <returns>An <see cref="ILectioRagBuilder"/> for method chaining.</returns>
    public static ILectioRagBuilder AddLectioRag(
        this IServiceCollection services,
        Action<LectioVectorStoreOptions>? configureVectorStore = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddOptions<LectioVectorStoreOptions>();
        services.AddOptions<LectioIngestionOptions>();
        if (configureVectorStore is not null)
        {
            services.Configure(configureVectorStore);
        }

        services.TryAddTransient<IIngestionPipeline, LectioIngestionPipeline>();
        services.TryAddTransient<IRetrievalPipeline, LectioRetrievalPipeline>();
        return new LectioRagBuilder(services);
    }

    /// <summary>
    /// Configures <see cref="LectioVectorStoreOptions"/> for the RAG pipelines.
    /// </summary>
    /// <param name="builder">The Lectio RAG builder.</param>
    /// <param name="configure">Callback configuring <see cref="LectioVectorStoreOptions"/>.</param>
    /// <returns>The same <see cref="ILectioRagBuilder"/> for method chaining.</returns>
    public static ILectioRagBuilder ConfigureVectorStore(
        this ILectioRagBuilder builder,
        Action<LectioVectorStoreOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(configure);

        builder.Services.Configure(configure);
        return builder;
    }

    /// <summary>
    /// Configures <see cref="LectioIngestionOptions"/> for the ingestion pipeline.
    /// </summary>
    /// <param name="builder">The Lectio RAG builder.</param>
    /// <param name="configure">Callback configuring <see cref="LectioIngestionOptions"/>.</param>
    /// <returns>The same <see cref="ILectioRagBuilder"/> for method chaining.</returns>
    public static ILectioRagBuilder ConfigureIngestion(
        this ILectioRagBuilder builder,
        Action<LectioIngestionOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(configure);

        builder.Services.Configure(configure);
        return builder;
    }

    /// <summary>
    /// Registers default singleton in-memory implementations for <see cref="IDocumentStore"/> (<see cref="InMemoryDocumentStore"/>)
    /// and <see cref="VectorStore"/> (<see cref="InMemoryLectioVectorStore"/>).
    /// </summary>
    /// <param name="builder">The Lectio RAG builder.</param>
    /// <returns>The same <see cref="ILectioRagBuilder"/> for method chaining.</returns>
    public static ILectioRagBuilder UseInMemoryStores(this ILectioRagBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.Services.Replace(ServiceDescriptor.Singleton<IDocumentStore, InMemoryDocumentStore>());
        builder.Services.Replace(ServiceDescriptor.Singleton<VectorStore, InMemoryLectioVectorStore>());
        return builder;
    }

    /// <summary>
    /// Registers <see cref="OpenAiCompatibleEmbeddingGenerator"/> as the active
    /// <see cref="IEmbeddingGenerator{TInput, TEmbedding}"/> backed by <c>IHttpClientFactory</c>.
    /// </summary>
    /// <param name="builder">The Lectio RAG builder.</param>
    /// <param name="configure">Callback configuring <see cref="OpenAiEmbeddingOptions"/>.</param>
    /// <returns>The same <see cref="ILectioRagBuilder"/> for method chaining.</returns>
    public static ILectioRagBuilder UseOpenAiCompatibleEmbedding(
        this ILectioRagBuilder builder,
        Action<OpenAiEmbeddingOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(configure);

        builder.Services.RemoveAll<IEmbeddingGenerator<string, Embedding<float>>>();
        builder.Services.AddOpenAiCompatibleEmbeddings(configure);
        return builder;
    }

    /// <summary>
    /// Registers <see cref="HttpReranker"/> as the active <see cref="IReranker"/> backed by <c>IHttpClientFactory</c>.
    /// </summary>
    /// <param name="builder">The Lectio RAG builder.</param>
    /// <param name="configure">Callback configuring <see cref="HttpRerankerOptions"/>.</param>
    /// <returns>The same <see cref="ILectioRagBuilder"/> for method chaining.</returns>
    public static ILectioRagBuilder UseHttpReranker(
        this ILectioRagBuilder builder,
        Action<HttpRerankerOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(configure);

        builder.Services.RemoveAll<IReranker>();
        builder.Services.AddHttpReranker(configure);
        return builder;
    }

    /// <summary>
    /// Registers or replaces <see cref="IDocumentStore"/> with <typeparamref name="TStore"/>.
    /// Defaults to <see cref="ServiceLifetime.Scoped"/> to accommodate EF Core <c>DbContext</c>-backed stores.
    /// </summary>
    /// <typeparam name="TStore">The custom <see cref="IDocumentStore"/> implementation type.</typeparam>
    /// <param name="builder">The Lectio RAG builder.</param>
    /// <param name="lifetime">Service lifetime for the registered store. Defaults to <see cref="ServiceLifetime.Scoped"/>.</param>
    /// <returns>The same <see cref="ILectioRagBuilder"/> for method chaining.</returns>
    public static ILectioRagBuilder UseDocumentStore<TStore>(
        this ILectioRagBuilder builder,
        ServiceLifetime lifetime = ServiceLifetime.Scoped)
        where TStore : class, IDocumentStore
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.Services.Replace(ServiceDescriptor.Describe(typeof(IDocumentStore), typeof(TStore), lifetime));
        return builder;
    }

    /// <summary>
    /// Registers or replaces <see cref="VectorStore"/> with <typeparamref name="TStore"/>.
    /// Defaults to <see cref="ServiceLifetime.Singleton"/>.
    /// </summary>
    /// <typeparam name="TStore">The custom <see cref="VectorStore"/> implementation type.</typeparam>
    /// <param name="builder">The Lectio RAG builder.</param>
    /// <param name="lifetime">Service lifetime for the registered vector store. Defaults to <see cref="ServiceLifetime.Singleton"/>.</param>
    /// <returns>The same <see cref="ILectioRagBuilder"/> for method chaining.</returns>
    public static ILectioRagBuilder UseVectorStore<TStore>(
        this ILectioRagBuilder builder,
        ServiceLifetime lifetime = ServiceLifetime.Singleton)
        where TStore : VectorStore
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.Services.Replace(ServiceDescriptor.Describe(typeof(VectorStore), typeof(TStore), lifetime));
        return builder;
    }

    /// <summary>
    /// Registers or replaces <see cref="IReranker"/> with <typeparamref name="TReranker"/>.
    /// Defaults to <see cref="ServiceLifetime.Singleton"/>.
    /// </summary>
    /// <typeparam name="TReranker">The custom <see cref="IReranker"/> implementation type.</typeparam>
    /// <param name="builder">The Lectio RAG builder.</param>
    /// <param name="lifetime">Service lifetime for the registered reranker. Defaults to <see cref="ServiceLifetime.Singleton"/>.</param>
    /// <returns>The same <see cref="ILectioRagBuilder"/> for method chaining.</returns>
    public static ILectioRagBuilder UseReranker<TReranker>(
        this ILectioRagBuilder builder,
        ServiceLifetime lifetime = ServiceLifetime.Singleton)
        where TReranker : class, IReranker
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.Services.Replace(ServiceDescriptor.Describe(typeof(IReranker), typeof(TReranker), lifetime));
        return builder;
    }

    /// <summary>
    /// Registers default in-memory implementations for <see cref="IDocumentStore"/> (<see cref="InMemoryDocumentStore"/>)
    /// and <see cref="VectorStore"/> (<see cref="InMemoryLectioVectorStore"/>) using <c>TryAdd</c> semantics.
    /// </summary>
    /// <param name="services">The target service collection.</param>
    /// <returns>The same <see cref="IServiceCollection"/> for method chaining.</returns>
    public static IServiceCollection AddInMemoryLectioRagStorage(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<IDocumentStore, InMemoryDocumentStore>();
        services.TryAddSingleton<VectorStore, InMemoryLectioVectorStore>();
        return services;
    }

    /// <summary>
    /// Registers <see cref="OpenAiCompatibleEmbeddingGenerator"/> as <see cref="IEmbeddingGenerator{TInput, TEmbedding}"/>
    /// backed by <c>IHttpClientFactory</c>.
    /// </summary>
    /// <param name="services">The target service collection.</param>
    /// <param name="configure">Callback configuring <see cref="OpenAiEmbeddingOptions"/>.</param>
    /// <returns>The same <see cref="IServiceCollection"/> for method chaining.</returns>
    public static IServiceCollection AddOpenAiCompatibleEmbeddings(
        this IServiceCollection services,
        Action<OpenAiEmbeddingOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);

        services.AddOptions<OpenAiEmbeddingOptions>();
        services.Configure(configure);
        services.AddHttpClient<IEmbeddingGenerator<string, Embedding<float>>, OpenAiCompatibleEmbeddingGenerator>(
            static (httpClient, sp) => new OpenAiCompatibleEmbeddingGenerator(
                httpClient,
                sp.GetRequiredService<IOptions<OpenAiEmbeddingOptions>>(),
                sp.GetService<ILogger<OpenAiCompatibleEmbeddingGenerator>>()));

        return services;
    }

    /// <summary>
    /// Registers <see cref="HttpReranker"/> as <see cref="IReranker"/> backed by <c>IHttpClientFactory</c>.
    /// </summary>
    /// <param name="services">The target service collection.</param>
    /// <param name="configure">Callback configuring <see cref="HttpRerankerOptions"/>.</param>
    /// <returns>The same <see cref="IServiceCollection"/> for method chaining.</returns>
    public static IServiceCollection AddHttpReranker(
        this IServiceCollection services,
        Action<HttpRerankerOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);

        services.AddOptions<HttpRerankerOptions>();
        services.Configure(configure);
        services.AddHttpClient<IReranker, HttpReranker>(
            static (httpClient, sp) => new HttpReranker(
                httpClient,
                sp.GetRequiredService<IOptions<HttpRerankerOptions>>(),
                sp.GetService<ILogger<HttpReranker>>()));

        return services;
    }
}
