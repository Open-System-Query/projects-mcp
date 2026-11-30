using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ProjectsMcp.Models;
using ProjectsMcp.Serialization;
using ProjectsMcp.Services;

namespace ProjectsMcp.Protocol;

public sealed class HttpTransport
{
    private readonly McpServer _server;
    private readonly ProjectCoordinator _coordinator;
    private readonly String _host;
    private readonly Int32 _port;
    private readonly String? _authToken;
    private readonly String _sessionId = Guid.NewGuid().ToString("N");

    public HttpTransport(
        McpServer server,
        ProjectCoordinator coordinator,
        String host,
        Int32 port,
        String? authToken)
    {
        _server = server;
        _coordinator = coordinator;
        _host = host;
        _port = port;
        _authToken = authToken;
    }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        using HttpListener listener = new();
        String prefix = $"http://{_host}:{_port}/";
        listener.Prefixes.Add(prefix);
        listener.Start();

        await Console.Error.WriteLineAsync($"projects-mcp HTTP transport listening on {prefix}mcp");

        using CancellationTokenRegistration registration = cancellationToken.Register(() =>
        {
            try
            {
                listener.Stop();
            }
            catch (ObjectDisposedException)
            {
            }
        });

        while (!cancellationToken.IsCancellationRequested)
        {
            HttpListenerContext context;
            try
            {
                context = await listener.GetContextAsync();
            }
            catch (HttpListenerException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }

            _ = Task.Run(() => HandleContextAsync(context), CancellationToken.None);
        }
    }

    private async Task HandleContextAsync(HttpListenerContext context)
    {
        HttpListenerRequest request = context.Request;
        HttpListenerResponse response = context.Response;

        try
        {
            response.Headers["Access-Control-Allow-Origin"] = "*";
            response.Headers["Access-Control-Allow-Methods"] = "GET, POST, DELETE, OPTIONS";
            response.Headers["Access-Control-Allow-Headers"] = "Content-Type, Authorization, Mcp-Session-Id";

            String path = (request.Url?.AbsolutePath ?? "/").TrimEnd('/');
            if (path.Length == 0)
            {
                path = "/";
            }

            if (String.Equals(request.HttpMethod, "OPTIONS", StringComparison.OrdinalIgnoreCase))
            {
                response.StatusCode = 204;
                response.Close();
                return;
            }

            if (String.Equals(path, "/health", StringComparison.OrdinalIgnoreCase)
                && String.Equals(request.HttpMethod, "GET", StringComparison.OrdinalIgnoreCase))
            {
                HealthResponse health = _coordinator.GetHealth();
                String healthJson = JsonSerializer.Serialize(health, ProjectsJsonContext.Default.HealthResponse);
                await WriteJsonAsync(response, 200, healthJson);
                return;
            }

            if (!IsAuthorized(request))
            {
                response.Headers["WWW-Authenticate"] = "Bearer";
                await WriteJsonAsync(response, 401, """{"error":"unauthorized"}""");
                return;
            }

            if (!String.Equals(path, "/mcp", StringComparison.OrdinalIgnoreCase)
                && !String.Equals(path, "/", StringComparison.OrdinalIgnoreCase))
            {
                await WriteJsonAsync(response, 404, """{"error":"not_found"}""");
                return;
            }

            if (String.Equals(request.HttpMethod, "DELETE", StringComparison.OrdinalIgnoreCase))
            {
                response.StatusCode = 204;
                response.Close();
                return;
            }

            if (!String.Equals(request.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase))
            {
                await WriteJsonAsync(response, 405, """{"error":"method_not_allowed"}""");
                return;
            }

            String body;
            using (StreamReader reader = new(request.InputStream, Encoding.UTF8))
            {
                body = await reader.ReadToEndAsync();
            }

            if (String.IsNullOrWhiteSpace(body))
            {
                await WriteJsonAsync(response, 400, """{"error":"empty_body"}""");
                return;
            }

            response.Headers["Mcp-Session-Id"] = _sessionId;

            JsonRpcResponse? rpcResponse = _server.HandleMessage(body);
            if (rpcResponse is null)
            {
                response.StatusCode = 202;
                response.Close();
                return;
            }

            String responseJson = JsonSerializer.Serialize(rpcResponse, ProjectsJsonContext.Default.JsonRpcResponse);
            await WriteJsonAsync(response, 200, responseJson);
        }
        catch (Exception ex)
        {
            try
            {
                JsonRpcResponse errorResponse = new()
                {
                    JsonRpc = "2.0",
                    Error = new JsonRpcError
                    {
                        Code = -32603,
                        Message = ex.Message
                    }
                };
                String errorJson = JsonSerializer.Serialize(errorResponse, ProjectsJsonContext.Default.JsonRpcResponse);
                await WriteJsonAsync(response, 500, errorJson);
            }
            catch (Exception)
            {
            }
        }
    }

    private Boolean IsAuthorized(HttpListenerRequest request)
    {
        if (String.IsNullOrEmpty(_authToken))
        {
            return true;
        }

        String? header = request.Headers["Authorization"];
        if (String.IsNullOrWhiteSpace(header))
        {
            return false;
        }

        const String prefix = "Bearer ";
        if (!header.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        String provided = header[prefix.Length..].Trim();
        Byte[] expectedBytes = Encoding.UTF8.GetBytes(_authToken);
        Byte[] providedBytes = Encoding.UTF8.GetBytes(provided);
        return expectedBytes.Length == providedBytes.Length
            && CryptographicOperations.FixedTimeEquals(expectedBytes, providedBytes);
    }

    private static async Task WriteJsonAsync(HttpListenerResponse response, Int32 statusCode, String json)
    {
        Byte[] buffer = Encoding.UTF8.GetBytes(json);
        response.StatusCode = statusCode;
        response.ContentType = "application/json; charset=utf-8";
        response.ContentLength64 = buffer.Length;
        await response.OutputStream.WriteAsync(buffer);
        response.Close();
    }
}
