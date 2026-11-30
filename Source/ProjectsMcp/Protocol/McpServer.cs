using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using ProjectsMcp.Models;
using ProjectsMcp.Serialization;
using ProjectsMcp.Services;
using ProjectsMcp.Storage;

namespace ProjectsMcp.Protocol;

public sealed class McpServer
{
    private const String DefaultProtocolVersion = "2025-03-26";
    private const String LegacyProtocolVersion = "2024-11-05";

    private readonly ProjectCoordinator _coordinator;
    private readonly List<ToolDefinition> _tools;

    public McpServer(ProjectCoordinator coordinator)
    {
        _coordinator = coordinator;
        _tools = ToolRegistry.CreateDefinitions();
    }

    public JsonRpcResponse? HandleMessage(String rawJson)
    {
        JsonRpcRequest? request;
        try
        {
            request = JsonSerializer.Deserialize(rawJson, ProjectsJsonContext.Default.JsonRpcRequest);
        }
        catch (JsonException ex)
        {
            return BuildErrorResponse(null, -32700, $"Parse error: {ex.Message}");
        }

        if (request is null || String.IsNullOrWhiteSpace(request.Method))
        {
            return BuildErrorResponse(request?.Id, -32600, "Invalid JSON-RPC request.");
        }

        return HandleRequest(request);
    }

    public JsonRpcResponse? HandleRequest(JsonRpcRequest request)
    {
        Boolean isNotification = !request.Id.HasValue || request.Id.Value.ValueKind == JsonValueKind.Null;

        if (request.Method.StartsWith("notifications/", StringComparison.Ordinal))
        {
            return null;
        }

        try
        {
            JsonElement resultElement = request.Method switch
            {
                "initialize" => HandleInitialize(request.Params),
                "ping" => ToElement(new EmptyResult(), ProjectsJsonContext.Default.EmptyResult),
                "tools/list" => ToElement(new ToolsListResult { Tools = _tools }, ProjectsJsonContext.Default.ToolsListResult),
                "tools/call" => ToElement(HandleToolCall(request.Params), ProjectsJsonContext.Default.ToolCallResult),
                "resources/list" => ToElement(HandleResourcesList(), ProjectsJsonContext.Default.ResourcesListResult),
                "resources/templates/list" => ToElement(HandleResourceTemplatesList(), ProjectsJsonContext.Default.ResourceTemplatesListResult),
                "resources/read" => ToElement(HandleResourceRead(request.Params), ProjectsJsonContext.Default.ResourceReadResult),
                "prompts/list" => ToElement(HandlePromptsList(), ProjectsJsonContext.Default.PromptsListResult),
                "prompts/get" => ToElement(HandlePromptGet(request.Params), ProjectsJsonContext.Default.PromptGetResult),
                _ => throw new InvalidOperationException($"Method not found: {request.Method}")
            };

            if (isNotification)
            {
                return null;
            }

            return new JsonRpcResponse
            {
                JsonRpc = "2.0",
                Id = request.Id,
                Result = resultElement
            };
        }
        catch (InvalidOperationException ex) when (ex.Message.StartsWith("Method not found:", StringComparison.Ordinal))
        {
            return isNotification ? null : BuildErrorResponse(request.Id, -32601, ex.Message);
        }
        catch (StoreException ex)
        {
            return isNotification ? null : BuildErrorResponse(request.Id, -32602, ex.Message);
        }
        catch (ArgumentException ex)
        {
            return isNotification ? null : BuildErrorResponse(request.Id, -32602, ex.Message);
        }
        catch (Exception ex)
        {
            return isNotification ? null : BuildErrorResponse(request.Id, -32603, $"Internal error: {ex.Message}");
        }
    }

    private static JsonElement HandleInitialize(JsonElement? parameters)
    {
        String negotiatedVersion = DefaultProtocolVersion;
        if (parameters.HasValue && parameters.Value.ValueKind == JsonValueKind.Object)
        {
            String? requestedVersion = GetOptionalString(parameters.Value, "protocolVersion");
            if (String.Equals(requestedVersion, LegacyProtocolVersion, StringComparison.Ordinal))
            {
                negotiatedVersion = LegacyProtocolVersion;
            }
        }

        InitializeResult result = new()
        {
            ProtocolVersion = negotiatedVersion,
            Capabilities = new ServerCapabilities
            {
                Tools = new ToolsCapability { ListChanged = false },
                Resources = new ResourcesCapability { Subscribe = false, ListChanged = false },
                Prompts = new PromptsCapability { ListChanged = false }
            },
            ServerInfo = new ImplementationInfo
            {
                Name = "projects-mcp",
                Version = "1.0.0"
            },
            Instructions = "Use projects-mcp as the persistent shared workspace across Claude, ChatGPT, and Gemini. Pass a consistent agentId, acquire a semaphore slot or claim an assignment before editing, pass expectedVersion for optimistic concurrency, check pendingUpdates in responses, and release assignments with a handoffNote when pausing or finishing."
        };

        return ToElement(result, ProjectsJsonContext.Default.InitializeResult);
    }

    private ToolCallResult HandleToolCall(JsonElement? parameters)
    {
        if (!parameters.HasValue || parameters.Value.ValueKind != JsonValueKind.Object)
        {
            throw new ArgumentException("Tool call params must be a JSON object.");
        }

        String toolName = GetRequiredString(parameters.Value, "name");
        JsonElement arguments = parameters.Value.TryGetProperty("arguments", out JsonElement rawArgs) && rawArgs.ValueKind == JsonValueKind.Object
            ? rawArgs
            : EmptyObject();

        try
        {
            String payloadJson = toolName switch
            {
                "project_list" => SerializeIndented(
                    _coordinator.ListProjects(GetOptionalString(arguments, "status")),
                    ProjectsIndentedJsonContext.Default.ProjectListPayload),

                "project_create" => SerializeIndented(
                    _coordinator.CreateProject(
                        GetOptionalString(arguments, "id"),
                        GetRequiredString(arguments, "name"),
                        GetOptionalString(arguments, "description"),
                        GetOptionalString(arguments, "goal"),
                        GetOptionalString(arguments, "repositoryPath"),
                        GetOptionalInt32(arguments, "maxConcurrentAgents"),
                        GetOptionalStringList(arguments, "constraints"),
                        GetOptionalStringMap(arguments, "sharedState"),
                        GetOptionalString(arguments, "agentId")),
                    ProjectsIndentedJsonContext.Default.ProjectDetailPayload),

                "project_get" => SerializeIndented(
                    _coordinator.GetProject(
                        GetRequiredString(arguments, "projectId"),
                        GetOptionalString(arguments, "agentId"),
                        GetOptionalInt32(arguments, "recentEventLimit") ?? 25,
                        GetOptionalBoolean(arguments, "acknowledgeUpdates") ?? true),
                    ProjectsIndentedJsonContext.Default.ProjectDetailPayload),

                "project_update" => SerializeIndented(
                    _coordinator.UpdateProject(
                        GetRequiredString(arguments, "projectId"),
                        GetOptionalString(arguments, "name"),
                        GetOptionalString(arguments, "description"),
                        GetOptionalString(arguments, "goal"),
                        GetOptionalString(arguments, "repositoryPath"),
                        GetOptionalString(arguments, "status"),
                        GetOptionalInt32(arguments, "maxConcurrentAgents"),
                        GetOptionalStringList(arguments, "constraints"),
                        GetOptionalStringMap(arguments, "setState"),
                        GetOptionalStringList(arguments, "removeStateKeys"),
                        GetOptionalInt64(arguments, "expectedVersion"),
                        GetOptionalString(arguments, "agentId")),
                    ProjectsIndentedJsonContext.Default.ProjectDetailPayload),

                "project_delete" => SerializeIndented(
                    _coordinator.DeleteProject(
                        GetRequiredString(arguments, "projectId"),
                        GetOptionalString(arguments, "agentId")),
                    ProjectsIndentedJsonContext.Default.DeletePayload),

                "semaphore_acquire" => SerializeIndented(
                    _coordinator.AcquireSemaphore(
                        GetRequiredString(arguments, "projectId"),
                        GetRequiredString(arguments, "agentId"),
                        GetOptionalString(arguments, "model"),
                        GetOptionalString(arguments, "purpose"),
                        GetOptionalStringList(arguments, "scopes"),
                        GetOptionalInt32(arguments, "leaseMinutes")),
                    ProjectsIndentedJsonContext.Default.SemaphoreAcquirePayload),

                "semaphore_renew" => SerializeIndented(
                    _coordinator.RenewSemaphore(
                        GetRequiredString(arguments, "projectId"),
                        GetRequiredString(arguments, "agentId"),
                        GetOptionalString(arguments, "assignmentId"),
                        GetOptionalInt32(arguments, "leaseMinutes")),
                    ProjectsIndentedJsonContext.Default.SemaphoreStatusPayload),

                "semaphore_release" => SerializeIndented(
                    _coordinator.ReleaseSemaphore(
                        GetRequiredString(arguments, "projectId"),
                        GetRequiredString(arguments, "agentId"),
                        GetOptionalBoolean(arguments, "releaseAssignments") ?? true),
                    ProjectsIndentedJsonContext.Default.SemaphoreReleasePayload),

                "semaphore_status" => SerializeIndented(
                    _coordinator.GetSemaphoreStatus(
                        GetRequiredString(arguments, "projectId"),
                        GetOptionalString(arguments, "agentId")),
                    ProjectsIndentedJsonContext.Default.SemaphoreStatusPayload),

                "assignment_create" => SerializeIndented(
                    _coordinator.CreateAssignment(
                        GetRequiredString(arguments, "projectId"),
                        GetOptionalString(arguments, "assignmentId"),
                        GetRequiredString(arguments, "title"),
                        GetOptionalString(arguments, "description"),
                        GetOptionalString(arguments, "priority"),
                        GetOptionalString(arguments, "preferredModel"),
                        GetOptionalStringList(arguments, "dependsOn"),
                        GetOptionalStepList(arguments, "steps"),
                        GetOptionalString(arguments, "agentId")),
                    ProjectsIndentedJsonContext.Default.AssignmentPayload),

                "assignment_update" => SerializeIndented(
                    _coordinator.UpdateAssignment(
                        GetRequiredString(arguments, "projectId"),
                        GetRequiredString(arguments, "assignmentId"),
                        GetOptionalString(arguments, "title"),
                        GetOptionalString(arguments, "description"),
                        GetOptionalString(arguments, "status"),
                        GetOptionalString(arguments, "priority"),
                        GetOptionalString(arguments, "preferredModel"),
                        GetOptionalStringList(arguments, "dependsOn"),
                        GetOptionalInt64(arguments, "expectedVersion"),
                        GetOptionalString(arguments, "agentId")),
                    ProjectsIndentedJsonContext.Default.AssignmentPayload),

                "assignment_claim" => SerializeIndented(
                    _coordinator.ClaimAssignment(
                        GetRequiredString(arguments, "projectId"),
                        GetRequiredString(arguments, "assignmentId"),
                        GetRequiredString(arguments, "agentId"),
                        GetOptionalString(arguments, "model"),
                        GetOptionalInt32(arguments, "leaseMinutes"),
                        GetOptionalBoolean(arguments, "force") ?? false,
                        GetOptionalBoolean(arguments, "ignoreDependencies") ?? false),
                    ProjectsIndentedJsonContext.Default.AssignmentPayload),

                "assignment_release" => SerializeIndented(
                    _coordinator.ReleaseAssignment(
                        GetRequiredString(arguments, "projectId"),
                        GetRequiredString(arguments, "assignmentId"),
                        GetRequiredString(arguments, "agentId"),
                        GetOptionalString(arguments, "nextStatus"),
                        GetOptionalString(arguments, "handoffNote"),
                        GetOptionalBoolean(arguments, "force") ?? false),
                    ProjectsIndentedJsonContext.Default.AssignmentPayload),

                "step_upsert" => SerializeIndented(
                    _coordinator.UpsertStep(
                        GetRequiredString(arguments, "projectId"),
                        GetRequiredString(arguments, "assignmentId"),
                        GetOptionalString(arguments, "stepId"),
                        GetOptionalString(arguments, "title"),
                        GetOptionalString(arguments, "details"),
                        GetOptionalString(arguments, "status"),
                        GetOptionalInt32(arguments, "order"),
                        GetOptionalString(arguments, "agentId")),
                    ProjectsIndentedJsonContext.Default.AssignmentPayload),

                "prompt_upsert" => SerializeIndented(
                    _coordinator.UpsertPrompt(
                        GetRequiredString(arguments, "projectId"),
                        GetOptionalString(arguments, "promptId"),
                        GetOptionalString(arguments, "title"),
                        GetOptionalString(arguments, "role"),
                        GetOptionalString(arguments, "targetModel"),
                        GetOptionalString(arguments, "content"),
                        GetOptionalStringList(arguments, "tags"),
                        GetOptionalInt64(arguments, "expectedVersion"),
                        GetOptionalString(arguments, "agentId")),
                    ProjectsIndentedJsonContext.Default.PromptPayload),

                "prompt_delete" => SerializeIndented(
                    _coordinator.DeletePrompt(
                        GetRequiredString(arguments, "projectId"),
                        GetRequiredString(arguments, "promptId"),
                        GetOptionalString(arguments, "agentId")),
                    ProjectsIndentedJsonContext.Default.DeletePayload),

                "note_add" => SerializeIndented(
                    _coordinator.AddNote(
                        GetRequiredString(arguments, "projectId"),
                        GetOptionalString(arguments, "assignmentId"),
                        GetOptionalString(arguments, "kind"),
                        GetRequiredString(arguments, "content"),
                        GetOptionalString(arguments, "agentId")),
                    ProjectsIndentedJsonContext.Default.NotePayload),

                "updates_pull" => SerializeIndented(
                    _coordinator.PullUpdates(
                        GetOptionalString(arguments, "projectId"),
                        GetOptionalString(arguments, "agentId"),
                        GetOptionalInt64(arguments, "sinceRevision"),
                        GetOptionalInt32(arguments, "limit") ?? 50,
                        GetOptionalBoolean(arguments, "advanceCursor") ?? true),
                    ProjectsIndentedJsonContext.Default.UpdatesPayload),

                _ => throw new StoreException("unknown_tool", $"Unknown tool '{toolName}'.")
            };

            return new ToolCallResult
            {
                Content =
                [
                    new ToolContentBlock
                    {
                        Type = "text",
                        Text = payloadJson
                    }
                ],
                IsError = false
            };
        }
        catch (StoreException ex)
        {
            String errorJson = SerializeIndented(ex.ToPayload(), ProjectsIndentedJsonContext.Default.ErrorPayload);
            return new ToolCallResult
            {
                Content =
                [
                    new ToolContentBlock
                    {
                        Type = "text",
                        Text = errorJson
                    }
                ],
                IsError = true
            };
        }
    }

    private ResourcesListResult HandleResourcesList()
    {
        ProjectListPayload list = _coordinator.ListProjects(null);
        List<ResourceDescriptor> resources =
        [
            new ResourceDescriptor
            {
                Uri = "projects://index",
                Name = "Projects Index",
                Description = "Summary of all projects, progression percentages, and active agent slots.",
                MimeType = "application/json"
            }
        ];

        foreach (ProjectSummary summary in list.Projects)
        {
            resources.Add(new ResourceDescriptor
            {
                Uri = $"projects://{summary.Id}",
                Name = summary.Name,
                Description = $"Full shared state, prompts, assignments, and progression for {summary.Name}.",
                MimeType = "application/json"
            });
        }

        return new ResourcesListResult
        {
            Resources = resources
        };
    }

    private static ResourceTemplatesListResult HandleResourceTemplatesList()
    {
        return new ResourceTemplatesListResult
        {
            ResourceTemplates =
            [
                new ResourceTemplateDescriptor
                {
                    UriTemplate = "projects://{projectId}",
                    Name = "Project State",
                    Description = "Complete shared state, assignments, steps, prompts, and recent events for a project.",
                    MimeType = "application/json"
                },
                new ResourceTemplateDescriptor
                {
                    UriTemplate = "projects://{projectId}/prompts",
                    Name = "Project Prompts",
                    Description = "All shared prompts and instructions stored on a project.",
                    MimeType = "application/json"
                },
                new ResourceTemplateDescriptor
                {
                    UriTemplate = "projects://{projectId}/events",
                    Name = "Project Events",
                    Description = "Recent changelog events for a project.",
                    MimeType = "application/json"
                },
                new ResourceTemplateDescriptor
                {
                    UriTemplate = "projects://{projectId}/semaphore",
                    Name = "Project Semaphore",
                    Description = "Active agent semaphore permits, locked scopes, and assignment leases.",
                    MimeType = "application/json"
                }
            ]
        };
    }

    private ResourceReadResult HandleResourceRead(JsonElement? parameters)
    {
        if (!parameters.HasValue || parameters.Value.ValueKind != JsonValueKind.Object)
        {
            throw new ArgumentException("Resource read params must be a JSON object.");
        }

        String uri = GetRequiredString(parameters.Value, "uri");
        const String prefix = "projects://";
        if (!uri.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new StoreException("invalid_uri", $"Unsupported resource URI '{uri}'.");
        }

        String remainder = uri[prefix.Length..].Trim('/');
        if (String.Equals(remainder, "index", StringComparison.OrdinalIgnoreCase))
        {
            String json = SerializeIndented(_coordinator.ListProjects(null), ProjectsIndentedJsonContext.Default.ProjectListPayload);
            return BuildResourceResult(uri, json);
        }

        String[] segments = remainder.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 1)
        {
            String json = SerializeIndented(_coordinator.GetProject(segments[0], null, 50, false), ProjectsIndentedJsonContext.Default.ProjectDetailPayload);
            return BuildResourceResult(uri, json);
        }

        if (segments.Length == 2)
        {
            String projectId = segments[0];
            String section = segments[1].ToLowerInvariant();
            String json = section switch
            {
                "prompts" => SerializeIndented(_coordinator.GetProjectPrompts(projectId), ProjectsIndentedJsonContext.Default.ListPromptRecord),
                "events" => SerializeIndented(_coordinator.GetProjectEvents(projectId, 100), ProjectsIndentedJsonContext.Default.ListEventRecord),
                "semaphore" => SerializeIndented(_coordinator.GetSemaphoreStatus(projectId, null), ProjectsIndentedJsonContext.Default.SemaphoreStatusPayload),
                _ => throw new StoreException("invalid_uri", $"Unsupported resource section '{section}'.")
            };

            return BuildResourceResult(uri, json);
        }

        throw new StoreException("invalid_uri", $"Unsupported resource URI '{uri}'.");
    }

    private static PromptsListResult HandlePromptsList()
    {
        return new PromptsListResult
        {
            Prompts =
            [
                new PromptDescriptor
                {
                    Name = "project_briefing",
                    Description = "Generate a full project onboarding briefing including goal, constraints, shared state, prompts, assignments, active locks, and unseen updates.",
                    Arguments =
                    [
                        new PromptArgumentDescriptor
                        {
                            Name = "projectId",
                            Description = "Project identifier.",
                            Required = true
                        },
                        new PromptArgumentDescriptor
                        {
                            Name = "agentId",
                            Description = "Optional calling agent identifier to include unseen updates.",
                            Required = false
                        }
                    ]
                },
                new PromptDescriptor
                {
                    Name = "assignment_handoff",
                    Description = "Generate a structured handoff briefing for a specific assignment so another AI model can continue seamlessly.",
                    Arguments =
                    [
                        new PromptArgumentDescriptor
                        {
                            Name = "projectId",
                            Description = "Project identifier.",
                            Required = true
                        },
                        new PromptArgumentDescriptor
                        {
                            Name = "assignmentId",
                            Description = "Assignment identifier.",
                            Required = true
                        }
                    ]
                }
            ]
        };
    }

    private PromptGetResult HandlePromptGet(JsonElement? parameters)
    {
        if (!parameters.HasValue || parameters.Value.ValueKind != JsonValueKind.Object)
        {
            throw new ArgumentException("Prompt get params must be a JSON object.");
        }

        String name = GetRequiredString(parameters.Value, "name");
        JsonElement arguments = parameters.Value.TryGetProperty("arguments", out JsonElement rawArgs) && rawArgs.ValueKind == JsonValueKind.Object
            ? rawArgs
            : EmptyObject();

        String text;
        String description;

        if (String.Equals(name, "project_briefing", StringComparison.OrdinalIgnoreCase))
        {
            String projectId = GetRequiredString(arguments, "projectId");
            String? agentId = GetOptionalString(arguments, "agentId");
            text = _coordinator.BuildProjectBriefingPrompt(projectId, agentId);
            description = $"Project briefing for {projectId}.";
        }
        else if (String.Equals(name, "assignment_handoff", StringComparison.OrdinalIgnoreCase))
        {
            String projectId = GetRequiredString(arguments, "projectId");
            String assignmentId = GetRequiredString(arguments, "assignmentId");
            text = _coordinator.BuildAssignmentHandoffPrompt(projectId, assignmentId);
            description = $"Assignment handoff for {projectId}/{assignmentId}.";
        }
        else
        {
            throw new StoreException("prompt_not_found", $"Unknown MCP prompt '{name}'.");
        }

        return new PromptGetResult
        {
            Description = description,
            Messages =
            [
                new PromptMessage
                {
                    Role = "user",
                    Content = new ToolContentBlock
                    {
                        Type = "text",
                        Text = text
                    }
                }
            ]
        };
    }

    private static ResourceReadResult BuildResourceResult(String uri, String json)
    {
        return new ResourceReadResult
        {
            Contents =
            [
                new ResourceContentEntry
                {
                    Uri = uri,
                    MimeType = "application/json",
                    Text = json
                }
            ]
        };
    }

    private static JsonRpcResponse BuildErrorResponse(JsonElement? id, Int32 code, String message)
    {
        return new JsonRpcResponse
        {
            JsonRpc = "2.0",
            Id = id,
            Error = new JsonRpcError
            {
                Code = code,
                Message = message
            }
        };
    }

    private static JsonElement ToElement<TValue>(TValue value, JsonTypeInfo<TValue> typeInfo)
    {
        return JsonSerializer.SerializeToElement(value, typeInfo);
    }

    private static String SerializeIndented<TValue>(TValue value, JsonTypeInfo<TValue> typeInfo)
    {
        return JsonSerializer.Serialize(value, typeInfo);
    }

    private static JsonElement EmptyObject()
    {
        using JsonDocument document = JsonDocument.Parse("{}");
        return document.RootElement.Clone();
    }

    private static String GetRequiredString(JsonElement element, String propertyName)
    {
        String? value = GetOptionalString(element, propertyName);
        if (String.IsNullOrWhiteSpace(value))
        {
            throw new StoreException("invalid_argument", $"Argument '{propertyName}' is required.");
        }

        return value;
    }

    private static String? GetOptionalString(JsonElement element, String propertyName)
    {
        if (!element.TryGetProperty(propertyName, out JsonElement property) || property.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (property.ValueKind != JsonValueKind.String)
        {
            throw new StoreException("invalid_argument", $"Argument '{propertyName}' must be a string.");
        }

        return property.GetString();
    }

    private static Int32? GetOptionalInt32(JsonElement element, String propertyName)
    {
        if (!element.TryGetProperty(propertyName, out JsonElement property) || property.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (property.ValueKind != JsonValueKind.Number || !property.TryGetInt32(out Int32 value))
        {
            throw new StoreException("invalid_argument", $"Argument '{propertyName}' must be an integer.");
        }

        return value;
    }

    private static Int64? GetOptionalInt64(JsonElement element, String propertyName)
    {
        if (!element.TryGetProperty(propertyName, out JsonElement property) || property.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (property.ValueKind != JsonValueKind.Number || !property.TryGetInt64(out Int64 value))
        {
            throw new StoreException("invalid_argument", $"Argument '{propertyName}' must be an integer.");
        }

        return value;
    }

    private static Boolean? GetOptionalBoolean(JsonElement element, String propertyName)
    {
        if (!element.TryGetProperty(propertyName, out JsonElement property) || property.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (property.ValueKind == JsonValueKind.True)
        {
            return true;
        }

        if (property.ValueKind == JsonValueKind.False)
        {
            return false;
        }

        throw new StoreException("invalid_argument", $"Argument '{propertyName}' must be a boolean.");
    }

    private static List<String>? GetOptionalStringList(JsonElement element, String propertyName)
    {
        if (!element.TryGetProperty(propertyName, out JsonElement property) || property.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (property.ValueKind != JsonValueKind.Array)
        {
            throw new StoreException("invalid_argument", $"Argument '{propertyName}' must be an array of strings.");
        }

        List<String> list = [];
        foreach (JsonElement item in property.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
            {
                throw new StoreException("invalid_argument", $"Items in '{propertyName}' must be strings.");
            }

            String? text = item.GetString();
            if (text is not null)
            {
                list.Add(text);
            }
        }

        return list;
    }

    private static Dictionary<String, String>? GetOptionalStringMap(JsonElement element, String propertyName)
    {
        if (!element.TryGetProperty(propertyName, out JsonElement property) || property.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (property.ValueKind != JsonValueKind.Object)
        {
            throw new StoreException("invalid_argument", $"Argument '{propertyName}' must be an object mapping strings to strings.");
        }

        Dictionary<String, String> map = new(StringComparer.Ordinal);
        foreach (JsonProperty entry in property.EnumerateObject())
        {
            map[entry.Name] = entry.Value.ValueKind == JsonValueKind.String
                ? entry.Value.GetString() ?? String.Empty
                : entry.Value.GetRawText();
        }

        return map;
    }

    private static List<StepInput>? GetOptionalStepList(JsonElement element, String propertyName)
    {
        if (!element.TryGetProperty(propertyName, out JsonElement property) || property.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (property.ValueKind != JsonValueKind.Array)
        {
            throw new StoreException("invalid_argument", $"Argument '{propertyName}' must be an array of step objects.");
        }

        List<StepInput> steps = [];
        foreach (JsonElement item in property.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                throw new StoreException("invalid_argument", "Each step must be a JSON object.");
            }

            steps.Add(new StepInput
            {
                Id = GetOptionalString(item, "id"),
                Title = GetRequiredString(item, "title"),
                Details = GetOptionalString(item, "details") ?? String.Empty,
                Status = GetOptionalString(item, "status") ?? "pending",
                Order = GetOptionalInt32(item, "order")
            });
        }

        return steps;
    }
}
