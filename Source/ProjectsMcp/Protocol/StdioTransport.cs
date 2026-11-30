using System.Text;
using System.Text.Json;
using ProjectsMcp.Models;
using ProjectsMcp.Serialization;

namespace ProjectsMcp.Protocol;

public sealed class StdioTransport
{
    private readonly McpServer _server;

    public StdioTransport(McpServer server)
    {
        _server = server;
    }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        UTF8Encoding utf8 = new(false);
        using Stream inputStream = Console.OpenStandardInput();
        using Stream outputStream = Console.OpenStandardOutput();
        using StreamReader reader = new(inputStream, utf8, false, 8192, true);
        using StreamWriter writer = new(outputStream, utf8, 8192, true)
        {
            NewLine = "\n",
            AutoFlush = true
        };

        while (!cancellationToken.IsCancellationRequested)
        {
            String? line;
            try
            {
                line = await reader.ReadLineAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            if (line is null)
            {
                break;
            }

            String trimmed = line.Trim();
            if (trimmed.Length == 0)
            {
                continue;
            }

            JsonRpcResponse? response = _server.HandleMessage(trimmed);
            if (response is not null)
            {
                String serialized = JsonSerializer.Serialize(response, ProjectsJsonContext.Default.JsonRpcResponse);
                await writer.WriteLineAsync(serialized);
            }
        }
    }
}
