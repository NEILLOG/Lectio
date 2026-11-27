using Microsoft.Extensions.DependencyInjection;

namespace Lectio.Extensions.DI;

/// <summary>
/// Fluent builder for configuring Lectio parsers, vision extractors, token counters, and chunkers.
/// </summary>
public interface ILectioBuilder
{
    /// <summary>
    /// Gets the underlying <see cref="IServiceCollection"/> where Lectio services are registered.
    /// </summary>
    IServiceCollection Services { get; }
}

/// <summary>
/// Default implementation of <see cref="ILectioBuilder"/>.
/// </summary>
public sealed class LectioBuilder : ILectioBuilder
{
    /// <summary>
    /// Initializes a new instance of <see cref="LectioBuilder"/>.
    /// </summary>
    /// <param name="services">The target <see cref="IServiceCollection"/>.</param>
    public LectioBuilder(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        Services = services;
    }

    /// <inheritdoc />
    public IServiceCollection Services { get; }
}
