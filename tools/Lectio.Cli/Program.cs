using Lectio.Cli;

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    cts.Cancel();
};

return await CliRunner.RunAsync(args, Console.Out, Console.Error, cts.Token).ConfigureAwait(false);
