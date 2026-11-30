using ProjectsMcp.Cli;
using ProjectsMcp.Protocol;
using ProjectsMcp.Services;
using ProjectsMcp.Storage;

namespace ProjectsMcp;

public static class Program
{
    public static async Task<Int32> Main(String[] args)
    {
        ServerOptions options;
        try
        {
            options = ServerOptions.Parse(args);
        }
        catch (ArgumentException ex)
        {
            await Console.Error.WriteLineAsync(ex.Message);
            await Console.Error.WriteLineAsync();
            await Console.Error.WriteLineAsync(ServerOptions.GetHelpText());
            return 2;
        }

        if (options.ShowHelp)
        {
            await Console.Out.WriteLineAsync(ServerOptions.GetHelpText());
            return 0;
        }

        if (options.ShowVersion)
        {
            await Console.Out.WriteLineAsync("projects-mcp 1.0.0");
            return 0;
        }

        ProjectStore store = new(options.DataFilePath);
        ProjectCoordinator coordinator = new(store);
        McpServer server = new(coordinator);

        using CancellationTokenSource cancellationSource = new();
        Console.CancelKeyPress += (Object? sender, ConsoleCancelEventArgs eventArgs) =>
        {
            eventArgs.Cancel = true;
            cancellationSource.Cancel();
        };

        if (options.UseHttp)
        {
            HttpTransport httpTransport = new(
                server,
                coordinator,
                options.Host,
                options.Port,
                options.AuthToken);
            await httpTransport.RunAsync(cancellationSource.Token);
            return 0;
        }

        StdioTransport stdioTransport = new(server);
        await stdioTransport.RunAsync(cancellationSource.Token);
        return 0;
    }
}
