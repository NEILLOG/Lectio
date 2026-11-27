using Microsoft.AspNetCore.Routing;

namespace Microsoft.AspNetCore.Builder;

/// <summary>
/// Endpoint routing extensions for mapping the Lectio MCP Streamable HTTP endpoint.
/// </summary>
public static class LectioMcpEndpointRouteBuilderExtensions
{
    /// <summary>
    /// Maps the Lectio MCP Streamable HTTP endpoint to the specified route pattern.
    /// </summary>
    /// <param name="endpoints">The endpoint route builder.</param>
    /// <param name="pattern">Route pattern prefix for the MCP endpoint. Defaults to <c>"/mcp"</c>.</param>
    /// <returns>An <see cref="IEndpointConventionBuilder"/> for configuring endpoint conventions such as authorization.</returns>
    public static IEndpointConventionBuilder MapLectioMcp(
        this IEndpointRouteBuilder endpoints,
        string pattern = "/mcp")
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentException.ThrowIfNullOrWhiteSpace(pattern);

        return endpoints.MapMcp(pattern);
    }
}
