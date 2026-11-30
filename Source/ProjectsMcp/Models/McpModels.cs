using System.Text.Json;
using System.Text.Json.Serialization;

namespace ProjectsMcp.Models;

public sealed class JsonRpcRequest
{
    [JsonPropertyName("jsonrpc")]
    public String JsonRpc { get; set; } = "2.0";

    [JsonPropertyName("id")]
    public JsonElement? Id { get; set; }

    [JsonPropertyName("method")]
    public String Method { get; set; } = String.Empty;

    [JsonPropertyName("params")]
    public JsonElement? Params { get; set; }
}

public sealed class JsonRpcResponse
{
    [JsonPropertyName("jsonrpc")]
    public String JsonRpc { get; set; } = "2.0";

    [JsonPropertyName("id")]
    public JsonElement? Id { get; set; }

    [JsonPropertyName("result")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonElement? Result { get; set; }

    [JsonPropertyName("error")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonRpcError? Error { get; set; }
}

public sealed class JsonRpcError
{
    [JsonPropertyName("code")]
    public Int32 Code { get; set; }

    [JsonPropertyName("message")]
    public String Message { get; set; } = String.Empty;

    [JsonPropertyName("data")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonElement? Data { get; set; }
}

public sealed class InitializeResult
{
    [JsonPropertyName("protocolVersion")]
    public String ProtocolVersion { get; set; } = "2025-03-26";

    [JsonPropertyName("capabilities")]
    public ServerCapabilities Capabilities { get; set; } = new();

    [JsonPropertyName("serverInfo")]
    public ImplementationInfo ServerInfo { get; set; } = new();

    [JsonPropertyName("instructions")]
    public String Instructions { get; set; } = String.Empty;
}

public sealed class ServerCapabilities
{
    [JsonPropertyName("tools")]
    public ToolsCapability Tools { get; set; } = new();

    [JsonPropertyName("resources")]
    public ResourcesCapability Resources { get; set; } = new();

    [JsonPropertyName("prompts")]
    public PromptsCapability Prompts { get; set; } = new();
}

public sealed class ToolsCapability
{
    [JsonPropertyName("listChanged")]
    public Boolean ListChanged { get; set; }
}

public sealed class ResourcesCapability
{
    [JsonPropertyName("subscribe")]
    public Boolean Subscribe { get; set; }

    [JsonPropertyName("listChanged")]
    public Boolean ListChanged { get; set; }
}

public sealed class PromptsCapability
{
    [JsonPropertyName("listChanged")]
    public Boolean ListChanged { get; set; }
}

public sealed class ImplementationInfo
{
    [JsonPropertyName("name")]
    public String Name { get; set; } = "projects-mcp";

    [JsonPropertyName("version")]
    public String Version { get; set; } = "1.0.0";
}

public sealed class ToolsListResult
{
    [JsonPropertyName("tools")]
    public List<ToolDefinition> Tools { get; set; } = [];
}

public sealed class ToolDefinition
{
    [JsonPropertyName("name")]
    public String Name { get; set; } = String.Empty;

    [JsonPropertyName("description")]
    public String Description { get; set; } = String.Empty;

    [JsonPropertyName("inputSchema")]
    public JsonElement InputSchema { get; set; }
}

public sealed class ToolCallResult
{
    [JsonPropertyName("content")]
    public List<ToolContentBlock> Content { get; set; } = [];

    [JsonPropertyName("isError")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public Boolean IsError { get; set; }
}

public sealed class ToolContentBlock
{
    [JsonPropertyName("type")]
    public String Type { get; set; } = "text";

    [JsonPropertyName("text")]
    public String Text { get; set; } = String.Empty;
}

public sealed class ResourcesListResult
{
    [JsonPropertyName("resources")]
    public List<ResourceDescriptor> Resources { get; set; } = [];
}

public sealed class ResourceDescriptor
{
    [JsonPropertyName("uri")]
    public String Uri { get; set; } = String.Empty;

    [JsonPropertyName("name")]
    public String Name { get; set; } = String.Empty;

    [JsonPropertyName("description")]
    public String Description { get; set; } = String.Empty;

    [JsonPropertyName("mimeType")]
    public String MimeType { get; set; } = "application/json";
}

public sealed class ResourceTemplatesListResult
{
    [JsonPropertyName("resourceTemplates")]
    public List<ResourceTemplateDescriptor> ResourceTemplates { get; set; } = [];
}

public sealed class ResourceTemplateDescriptor
{
    [JsonPropertyName("uriTemplate")]
    public String UriTemplate { get; set; } = String.Empty;

    [JsonPropertyName("name")]
    public String Name { get; set; } = String.Empty;

    [JsonPropertyName("description")]
    public String Description { get; set; } = String.Empty;

    [JsonPropertyName("mimeType")]
    public String MimeType { get; set; } = "application/json";
}

public sealed class ResourceReadResult
{
    [JsonPropertyName("contents")]
    public List<ResourceContentEntry> Contents { get; set; } = [];
}

public sealed class ResourceContentEntry
{
    [JsonPropertyName("uri")]
    public String Uri { get; set; } = String.Empty;

    [JsonPropertyName("mimeType")]
    public String MimeType { get; set; } = "application/json";

    [JsonPropertyName("text")]
    public String Text { get; set; } = String.Empty;
}

public sealed class PromptsListResult
{
    [JsonPropertyName("prompts")]
    public List<PromptDescriptor> Prompts { get; set; } = [];
}

public sealed class PromptDescriptor
{
    [JsonPropertyName("name")]
    public String Name { get; set; } = String.Empty;

    [JsonPropertyName("description")]
    public String Description { get; set; } = String.Empty;

    [JsonPropertyName("arguments")]
    public List<PromptArgumentDescriptor> Arguments { get; set; } = [];
}

public sealed class PromptArgumentDescriptor
{
    [JsonPropertyName("name")]
    public String Name { get; set; } = String.Empty;

    [JsonPropertyName("description")]
    public String Description { get; set; } = String.Empty;

    [JsonPropertyName("required")]
    public Boolean Required { get; set; }
}

public sealed class PromptGetResult
{
    [JsonPropertyName("description")]
    public String Description { get; set; } = String.Empty;

    [JsonPropertyName("messages")]
    public List<PromptMessage> Messages { get; set; } = [];
}

public sealed class PromptMessage
{
    [JsonPropertyName("role")]
    public String Role { get; set; } = "user";

    [JsonPropertyName("content")]
    public ToolContentBlock Content { get; set; } = new();
}

public sealed class EmptyResult
{
}

public sealed class HealthResponse
{
    [JsonPropertyName("status")]
    public String Status { get; set; } = "ok";

    [JsonPropertyName("server")]
    public String Server { get; set; } = "projects-mcp";

    [JsonPropertyName("version")]
    public String Version { get; set; } = "1.0.0";

    [JsonPropertyName("revision")]
    public Int64 Revision { get; set; }

    [JsonPropertyName("projects")]
    public Int32 Projects { get; set; }
}
