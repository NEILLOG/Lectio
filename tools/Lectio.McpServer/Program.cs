using System.Text;
using Lectio.McpServer;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

TryConfigureUtf8Console();

McpServerCliOptions cliOptions = McpServerCliOptions.Parse(args);
if (cliOptions.ShowHelp)
{
    await Console.Out.WriteLineAsync(McpServerCliOptions.HelpText).ConfigureAwait(false);
    return 0;
}

if (cliOptions.ShowVersion)
{
    await Console.Out.WriteLineAsync(McpServerCliOptions.VersionText).ConfigureAwait(false);
    return 0;
}

if (cliOptions.ErrorMessage is not null)
{
    await Console.Error.WriteLineAsync($"Error: {cliOptions.ErrorMessage}").ConfigureAwait(false);
    await Console.Error.WriteLineAsync("Run 'lectio-mcp --help' for usage information.").ConfigureAwait(false);
    return 1;
}

// Use CreateEmptyApplicationBuilder with DisableDefaults = true so Host does not attach
// PhysicalFileProvider watchers (FSEvents on macOS) and starts instantaneously.
HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings
{
    DisableDefaults = true,
});

builder.Logging.AddConsole(static consoleOptions =>
{
    // Route all diagnostic logs to stderr so stdout remains clean for MCP JSON-RPC frames.
    consoleOptions.LogToStandardErrorThreshold = LogLevel.Trace;
});

builder.Services.AddOpenSourceLectioServices(cliOptions);
builder.Services
    .AddMcpServer(static options =>
    {
        options.ServerInfo = new()
        {
            Name = "lectio-mcp",
            Version = McpServerCliOptions.ServerVersion,
        };
    })
    .WithStdioServerTransport()
    .WithTools<LectioLocalMcpTools>();

using IHost host = builder.Build();
await host.RunAsync().ConfigureAwait(false);
return 0;

static void TryConfigureUtf8Console()
{
    try
    {
        var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        Console.InputEncoding = utf8NoBom;
        Console.OutputEncoding = utf8NoBom;
    }
    catch (IOException)
    {
        // Ignore when running without an attached OS console handle.
    }
}
