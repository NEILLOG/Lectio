using Lectio.Rag;
using Lectio.Rag.Abstractions;
using Lectio.Rag.EntityFrameworkCore;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>
/// Fluent DI registration for the EF Core document store.
/// </summary>
public static class LectioEfServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="EfDocumentStore{TContext}"/> as the singleton <see cref="IDocumentStore"/>.
    /// <typeparamref name="TContext"/> must already be registered (e.g. <c>AddDbContext</c>) and its model must
    /// call <see cref="LectioModelBuilderExtensions.ApplyLectioDocumentStore"/>.
    /// </summary>
    /// <typeparam name="TContext">The application's DbContext type.</typeparam>
    /// <param name="builder">The Lectio RAG builder.</param>
    /// <returns>The same builder for chaining.</returns>
    public static ILectioRagBuilder UseEfDocumentStore<TContext>(this ILectioRagBuilder builder)
        where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.Services.Replace(ServiceDescriptor.Singleton<IDocumentStore>(
            static sp => new EfDocumentStore<TContext>(sp.GetRequiredService<IServiceScopeFactory>())));
        return builder;
    }
}
