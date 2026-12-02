using Lectio.Mcp;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ModelContextProtocol.AspNetCore;
using ModelContextProtocol.Server;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>
/// Dependency injection registration extensions for Lectio MCP server integration.
/// </summary>
public static class LectioMcpServiceCollectionExtensions
{
    /// <summary>
    /// Registers the Lectio MCP server with Streamable HTTP transport and <see cref="LectioMcpTools"/>.
    /// The caller must register an <see cref="IRagQueryProvider"/> implementation separately.
    /// </summary>
    /// <param name="services">The target service collection.</param>
    /// <param name="configureServer">Optional callback to configure <see cref="McpServerOptions"/>.</param>
    /// <param name="configureTransport">Optional callback to configure <see cref="HttpServerTransportOptions"/>.</param>
    /// <returns>The <see cref="IMcpServerBuilder"/> for further MCP customization.</returns>
    public static IMcpServerBuilder AddLectioMcp(
        this IServiceCollection services,
        Action<McpServerOptions>? configureServer = null,
        Action<HttpServerTransportOptions>? configureTransport = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        var builder = configureServer is null
            ? services.AddMcpServer()
            : services.AddMcpServer(configureServer);

        builder = configureTransport is null
            ? builder.WithHttpTransport()
            : builder.WithHttpTransport(configureTransport);

        return builder.WithTools<LectioMcpTools>();
    }

    /// <summary>
    /// Registers the Lectio MCP server with Streamable HTTP transport, <see cref="LectioMcpTools"/>,
    /// and a scoped <typeparamref name="TProvider"/> implementation of <see cref="IRagQueryProvider"/>.
    /// </summary>
    /// <typeparam name="TProvider">Concrete <see cref="IRagQueryProvider"/> implementation type.</typeparam>
    /// <param name="services">The target service collection.</param>
    /// <param name="configureServer">Optional callback to configure <see cref="McpServerOptions"/>.</param>
    /// <param name="configureTransport">Optional callback to configure <see cref="HttpServerTransportOptions"/>.</param>
    /// <returns>The <see cref="IMcpServerBuilder"/> for further MCP customization.</returns>
    public static IMcpServerBuilder AddLectioMcp<TProvider>(
        this IServiceCollection services,
        Action<McpServerOptions>? configureServer = null,
        Action<HttpServerTransportOptions>? configureTransport = null)
        where TProvider : class, IRagQueryProvider
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddScoped<IRagQueryProvider, TProvider>();
        return services.AddLectioMcp(configureServer, configureTransport);
    }

    /// <summary>
    /// Registers the Lectio MCP server with Streamable HTTP transport, <see cref="LectioMcpTools"/>,
    /// and the scoped <see cref="LectioRagQueryProvider"/> bridge backed by
    /// <see cref="Lectio.Rag.Abstractions.IRetrievalPipeline"/> and
    /// <see cref="Lectio.Rag.Abstractions.IDocumentStore"/>.
    /// </summary>
    /// <param name="services">The target service collection.</param>
    /// <param name="configureServer">Optional callback to configure <see cref="McpServerOptions"/>.</param>
    /// <param name="configureTransport">Optional callback to configure <see cref="HttpServerTransportOptions"/>.</param>
    /// <returns>The <see cref="IMcpServerBuilder"/> for further MCP customization.</returns>
    public static IMcpServerBuilder AddLectioMcpWithRag(
        this IServiceCollection services,
        Action<McpServerOptions>? configureServer = null,
        Action<HttpServerTransportOptions>? configureTransport = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        return services.AddLectioMcp<LectioRagQueryProvider>(configureServer, configureTransport);
    }
}
