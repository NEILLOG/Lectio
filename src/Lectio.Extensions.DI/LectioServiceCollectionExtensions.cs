using Lectio.Abstractions;
using Lectio.Chunking;
using Lectio.Extensions.DI;
using Lectio.Parsers.Aspose;
using Lectio.Parsers.OpenSource;
using Lectio.Parsers.Text;
using Lectio.Vision;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>
/// Fluent dependency injection registration extensions for Lectio document parsing, vision enrichment, and chunking.
/// </summary>
public static class LectioServiceCollectionExtensions
{
    /// <summary>
    /// Registers core Lectio pipeline services (<see cref="ILectioPipeline"/>, <see cref="ITokenCounter"/>,
    /// and <see cref="IDocumentChunker"/>) using <c>TryAdd</c> semantics and returns an <see cref="ILectioBuilder"/>
    /// for configuring parsers, vision extractors, and chunking strategies.
    /// </summary>
    /// <param name="services">The target service collection.</param>
    /// <returns>An <see cref="ILectioBuilder"/> for fluent configuration.</returns>
    public static ILectioBuilder AddLectio(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<ITokenCounter, HeuristicTokenCounter>();
        services.TryAddSingleton<IDocumentChunker, StructureAwareChunker>();
        services.TryAddTransient<ILectioPipeline, LectioPipeline>();

        return new LectioBuilder(services);
    }

    /// <summary>
    /// Registers plain text, Markdown, source code, CSV/TSV, and standalone image parsers from <c>Lectio.Parsers.Text</c>.
    /// </summary>
    /// <param name="builder">The Lectio builder.</param>
    /// <param name="configure">Optional callback to configure <see cref="TextParserOptions"/>.</param>
    /// <returns>The same <see cref="ILectioBuilder"/> for method chaining.</returns>
    public static ILectioBuilder UseTextParsers(
        this ILectioBuilder builder,
        Action<TextParserOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.Services.AddOptions<TextParserOptions>();
        if (configure is not null)
        {
            builder.Services.Configure(configure);
        }

        builder.Services.TryAddSingleton(static sp => sp.GetRequiredService<IOptions<TextParserOptions>>().Value);
        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IDocumentParser, PlainTextParser>());
        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IDocumentParser, CsvParser>());
        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IDocumentParser, ImageDocumentParser>());

        return builder;
    }

    /// <summary>
    /// Registers open-source Office and PDF parsers (<c>.docx</c>, <c>.xlsx</c>, <c>.xls</c>, <c>.pptx</c>, <c>.pdf</c>)
    /// from <c>Lectio.Parsers.OpenSource</c>.
    /// </summary>
    /// <param name="builder">The Lectio builder.</param>
    /// <param name="configure">Optional callback to configure <see cref="OpenSourceParserOptions"/>.</param>
    /// <param name="configurePdf">Optional callback to configure <see cref="OpenSourcePdfOptions"/>.</param>
    /// <returns>The same <see cref="ILectioBuilder"/> for method chaining.</returns>
    public static ILectioBuilder UseOpenSourceParsers(
        this ILectioBuilder builder,
        Action<OpenSourceParserOptions>? configure = null,
        Action<OpenSourcePdfOptions>? configurePdf = null)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.Services.AddOptions<OpenSourceParserOptions>();
        if (configure is not null)
        {
            builder.Services.Configure(configure);
        }

        builder.Services.TryAddSingleton(static sp => sp.GetRequiredService<IOptions<OpenSourceParserOptions>>().Value);

        builder.Services.AddOptions<OpenSourcePdfOptions>();
        if (configurePdf is not null)
        {
            builder.Services.Configure(configurePdf);
        }

        builder.Services.TryAddSingleton(static sp => sp.GetRequiredService<IOptions<OpenSourcePdfOptions>>().Value);

        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IDocumentParser, OpenXmlWordParser>());
        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IDocumentParser, OpenSourceExcelParser>());
        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IDocumentParser, OpenXmlPowerPointParser>());
        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IDocumentParser, OpenSourcePdfParser>());

        return builder;
    }

    /// <summary>
    /// Registers the singleton <see cref="AsposeLicenseBootstrapper"/> and all four enterprise Aspose parsers
    /// (Word, Excel, PowerPoint, PDF) from <c>Lectio.Parsers.Aspose</c>.
    /// With default priority (<c>200</c>), Aspose parsers automatically override open-source parsers (<c>100</c>) for overlapping extensions.
    /// </summary>
    /// <param name="builder">The Lectio builder.</param>
    /// <param name="configureLicense">Optional callback to configure <see cref="AsposeLicenseOptions"/>.</param>
    /// <param name="configureParser">Optional callback to configure <see cref="AsposeParserOptions"/>.</param>
    /// <returns>The same <see cref="ILectioBuilder"/> for method chaining.</returns>
    public static ILectioBuilder UseAsposeParsers(
        this ILectioBuilder builder,
        Action<AsposeLicenseOptions>? configureLicense = null,
        Action<AsposeParserOptions>? configureParser = null)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.Services.AddOptions<AsposeLicenseOptions>();
        if (configureLicense is not null)
        {
            builder.Services.Configure(configureLicense);
        }

        builder.Services.TryAddSingleton(static sp => sp.GetRequiredService<IOptions<AsposeLicenseOptions>>().Value);

        builder.Services.AddOptions<AsposeParserOptions>();
        if (configureParser is not null)
        {
            builder.Services.Configure(configureParser);
        }

        builder.Services.TryAddSingleton(static sp =>
        {
            AsposeParserOptions options = sp.GetRequiredService<IOptions<AsposeParserOptions>>().Value;
            options.License = sp.GetRequiredService<AsposeLicenseOptions>();
            return options;
        });

        builder.Services.TryAddSingleton<AsposeLicenseBootstrapper>();
        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IDocumentParser, AsposeWordParser>());
        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IDocumentParser, AsposeExcelParser>());
        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IDocumentParser, AsposePowerPointParser>());
        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IDocumentParser, AsposePdfParser>());

        return builder;
    }

    /// <summary>
    /// Registers <see cref="OpenAiCompatibleVisionExtractor"/> as the <see cref="IVisionExtractor"/> service
    /// backed by <c>IHttpClientFactory</c> via <c>AddHttpClient</c>.
    /// </summary>
    /// <param name="builder">The Lectio builder.</param>
    /// <param name="configure">Callback configuring <see cref="OpenAiVisionOptions"/>.</param>
    /// <returns>The same <see cref="ILectioBuilder"/> for method chaining.</returns>
    public static ILectioBuilder UseOpenAiVision(
        this ILectioBuilder builder,
        Action<OpenAiVisionOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(configure);

        builder.Services.AddOptions<OpenAiVisionOptions>();
        builder.Services.Configure(configure);
        builder.Services.AddHttpClient<IVisionExtractor, OpenAiCompatibleVisionExtractor>(
            static (httpClient, sp) => new OpenAiCompatibleVisionExtractor(
                httpClient,
                sp.GetRequiredService<IOptions<OpenAiVisionOptions>>(),
                sp.GetService<ILogger<OpenAiCompatibleVisionExtractor>>()));

        return builder;
    }

    /// <summary>
    /// Configures the default structure-aware chunker (<see cref="StructureAwareChunker"/>) and ensures
    /// <see cref="HeuristicTokenCounter"/> is registered if no custom <see cref="ITokenCounter"/> exists.
    /// </summary>
    /// <param name="builder">The Lectio builder.</param>
    /// <returns>The same <see cref="ILectioBuilder"/> for method chaining.</returns>
    public static ILectioBuilder UseDefaultChunker(this ILectioBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.Services.TryAddSingleton<ITokenCounter, HeuristicTokenCounter>();
        builder.Services.Replace(ServiceDescriptor.Singleton<IDocumentChunker, StructureAwareChunker>());

        return builder;
    }

    /// <summary>
    /// Replaces the registered <see cref="ITokenCounter"/> with <typeparamref name="TTokenCounter"/>.
    /// </summary>
    /// <typeparam name="TTokenCounter">The custom <see cref="ITokenCounter"/> implementation type.</typeparam>
    /// <param name="builder">The Lectio builder.</param>
    /// <returns>The same <see cref="ILectioBuilder"/> for method chaining.</returns>
    public static ILectioBuilder UseTokenCounter<TTokenCounter>(this ILectioBuilder builder)
        where TTokenCounter : class, ITokenCounter
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.Services.Replace(ServiceDescriptor.Singleton<ITokenCounter, TTokenCounter>());
        return builder;
    }

    /// <summary>
    /// Replaces the registered <see cref="IDocumentChunker"/> with <typeparamref name="TChunker"/>.
    /// </summary>
    /// <typeparam name="TChunker">The custom <see cref="IDocumentChunker"/> implementation type.</typeparam>
    /// <param name="builder">The Lectio builder.</param>
    /// <returns>The same <see cref="ILectioBuilder"/> for method chaining.</returns>
    public static ILectioBuilder UseChunker<TChunker>(this ILectioBuilder builder)
        where TChunker : class, IDocumentChunker
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.Services.Replace(ServiceDescriptor.Singleton<IDocumentChunker, TChunker>());
        return builder;
    }

    /// <summary>
    /// Registers or replaces the active <see cref="IVisionExtractor"/> with <typeparamref name="TVisionExtractor"/>.
    /// </summary>
    /// <typeparam name="TVisionExtractor">The custom <see cref="IVisionExtractor"/> implementation type.</typeparam>
    /// <param name="builder">The Lectio builder.</param>
    /// <returns>The same <see cref="ILectioBuilder"/> for method chaining.</returns>
    public static ILectioBuilder UseVisionExtractor<TVisionExtractor>(this ILectioBuilder builder)
        where TVisionExtractor : class, IVisionExtractor
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.Services.Replace(ServiceDescriptor.Singleton<IVisionExtractor, TVisionExtractor>());
        return builder;
    }

    /// <summary>
    /// Registers an additional custom <see cref="IDocumentParser"/> implementation.
    /// </summary>
    /// <typeparam name="TParser">The custom <see cref="IDocumentParser"/> implementation type.</typeparam>
    /// <param name="builder">The Lectio builder.</param>
    /// <returns>The same <see cref="ILectioBuilder"/> for method chaining.</returns>
    public static ILectioBuilder AddParser<TParser>(this ILectioBuilder builder)
        where TParser : class, IDocumentParser
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IDocumentParser, TParser>());
        return builder;
    }
}
