using System.Text.Json.Serialization;
using ProjectsMcp.Models;

namespace ProjectsMcp.Serialization;

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true,
    WriteIndented = false,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(WorkspaceState))]
[JsonSerializable(typeof(ProjectRecord))]
[JsonSerializable(typeof(PromptRecord))]
[JsonSerializable(typeof(AssignmentRecord))]
[JsonSerializable(typeof(StepRecord))]
[JsonSerializable(typeof(NoteRecord))]
[JsonSerializable(typeof(LeaseRecord))]
[JsonSerializable(typeof(SemaphoreSlotRecord))]
[JsonSerializable(typeof(EventRecord))]
[JsonSerializable(typeof(List<PromptRecord>))]
[JsonSerializable(typeof(List<EventRecord>))]
[JsonSerializable(typeof(JsonRpcRequest))]
[JsonSerializable(typeof(JsonRpcResponse))]
[JsonSerializable(typeof(JsonRpcError))]
[JsonSerializable(typeof(InitializeResult))]
[JsonSerializable(typeof(ToolsListResult))]
[JsonSerializable(typeof(ToolCallResult))]
[JsonSerializable(typeof(ResourcesListResult))]
[JsonSerializable(typeof(ResourceTemplatesListResult))]
[JsonSerializable(typeof(ResourceReadResult))]
[JsonSerializable(typeof(PromptsListResult))]
[JsonSerializable(typeof(PromptGetResult))]
[JsonSerializable(typeof(EmptyResult))]
[JsonSerializable(typeof(HealthResponse))]
[JsonSerializable(typeof(ProjectListPayload))]
[JsonSerializable(typeof(ProjectDetailPayload))]
[JsonSerializable(typeof(AssignmentPayload))]
[JsonSerializable(typeof(PromptPayload))]
[JsonSerializable(typeof(NotePayload))]
[JsonSerializable(typeof(SemaphoreStatusPayload))]
[JsonSerializable(typeof(SemaphoreAcquirePayload))]
[JsonSerializable(typeof(SemaphoreReleasePayload))]
[JsonSerializable(typeof(DeletePayload))]
[JsonSerializable(typeof(UpdatesPayload))]
[JsonSerializable(typeof(ErrorPayload))]
[JsonSerializable(typeof(StepInput))]
[JsonSerializable(typeof(List<StepInput>))]
[JsonSerializable(typeof(Dictionary<String, String>))]
[JsonSerializable(typeof(List<String>))]
public sealed partial class ProjectsJsonContext : JsonSerializerContext
{
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true,
    WriteIndented = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(WorkspaceState))]
[JsonSerializable(typeof(ProjectListPayload))]
[JsonSerializable(typeof(ProjectDetailPayload))]
[JsonSerializable(typeof(AssignmentPayload))]
[JsonSerializable(typeof(PromptPayload))]
[JsonSerializable(typeof(NotePayload))]
[JsonSerializable(typeof(SemaphoreStatusPayload))]
[JsonSerializable(typeof(SemaphoreAcquirePayload))]
[JsonSerializable(typeof(SemaphoreReleasePayload))]
[JsonSerializable(typeof(DeletePayload))]
[JsonSerializable(typeof(UpdatesPayload))]
[JsonSerializable(typeof(ErrorPayload))]
[JsonSerializable(typeof(List<PromptRecord>))]
[JsonSerializable(typeof(List<EventRecord>))]
public sealed partial class ProjectsIndentedJsonContext : JsonSerializerContext
{
}
