using Lectio.Abstractions;
using Lectio.Chunking;
using Lectio.Parsers.OpenSource;
using Lectio.Parsers.Text;
using Lectio.Vision;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Lectio.McpServer;

/// <summary>
/// Dependency injection registration helpers for the pure open-source <c>lectio-mcp</c> server.
/// </summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers all open-source Lectio parsers, chunker, optional vision extractor, and <see cref="OpenSourceDocumentService"/>.
    /// </summary>
    /// <param name="services">Target service collection.</param>
    /// <param name="cliOptions">Parsed CLI and environment options.</param>
    /// <returns>The same <see cref="IServiceCollection"/> for chaining.</returns>
    public static IServiceCollection AddOpenSourceLectioServices(
        this IServiceCollection services,
        McpServerCliOptions cliOptions)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(cliOptions);

        services.AddSingleton(cliOptions);

        services.AddSingleton(new TextParserOptions
        {
            MaxFileSizeBytes = cliOptions.MaxFileSizeBytes,
        });
        services.AddSingleton(new OpenSourceParserOptions
        {
            MaxFileSizeBytes = cliOptions.MaxFileSizeBytes,
        });
        services.AddSingleton(new OpenSourcePdfOptions
        {
            MaxFileSizeBytes = cliOptions.MaxFileSizeBytes,
        });

        services.TryAddEnumerable(ServiceDescriptor.Singleton<IDocumentParser, PlainTextParser>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IDocumentParser, CsvParser>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IDocumentParser, ImageDocumentParser>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IDocumentParser, OpenXmlWordParser>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IDocumentParser, OpenSourceExcelParser>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IDocumentParser, OpenXmlPowerPointParser>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IDocumentParser, OpenSourcePdfParser>());

        services.TryAddSingleton<ITokenCounter, HeuristicTokenCounter>();
        services.TryAddSingleton<IDocumentChunker, StructureAwareChunker>();

        if (cliOptions.HasVisionConfigured)
        {
            services.AddOptions<OpenAiVisionOptions>();
            services.Configure<OpenAiVisionOptions>(vision =>
            {
                vision.Endpoint = cliOptions.VisionUrl!;
                if (!string.IsNullOrWhiteSpace(cliOptions.VisionModel))
                {
                    vision.Model = cliOptions.VisionModel;
                }

                if (!string.IsNullOrWhiteSpace(cliOptions.VisionKey))
                {
                    vision.ApiKey = cliOptions.VisionKey;
                }
            });

            services.AddHttpClient<IVisionExtractor, OpenAiCompatibleVisionExtractor>(
                static (httpClient, sp) => new OpenAiCompatibleVisionExtractor(
                    httpClient,
                    sp.GetRequiredService<IOptions<OpenAiVisionOptions>>(),
                    sp.GetService<ILogger<OpenAiCompatibleVisionExtractor>>()));
        }

        services.TryAddSingleton<OpenSourceDocumentService>();
        return services;
    }
}
