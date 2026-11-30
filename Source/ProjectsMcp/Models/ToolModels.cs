using System.Text.Json.Serialization;

namespace ProjectsMcp.Models;

public sealed class ProgressSummary
{
    public Int32 TotalAssignments { get; set; }

    public Int32 CompletedAssignments { get; set; }

    public Int32 ActiveAssignments { get; set; }

    public Int32 BlockedAssignments { get; set; }

    public Int32 TotalSteps { get; set; }

    public Int32 CompletedSteps { get; set; }

    public Double CompletionPercent { get; set; }
}

public sealed class ProjectSummary
{
    public String Id { get; set; } = String.Empty;

    public String Name { get; set; } = String.Empty;

    public String Description { get; set; } = String.Empty;

    public String Status { get; set; } = String.Empty;

    public Int32 MaxConcurrentAgents { get; set; }

    public Int32 ActiveAgents { get; set; }

    public Int32 PromptCount { get; set; }

    public ProgressSummary Progress { get; set; } = new();

    public Int64 Version { get; set; }

    public DateTimeOffset UpdatedAtUtc { get; set; }

    public String UpdatedBy { get; set; } = String.Empty;
}

public sealed class ProjectListPayload
{
    public Int64 Revision { get; set; }

    public List<ProjectSummary> Projects { get; set; } = [];
}

public sealed class ProjectDetailPayload
{
    public Int64 Revision { get; set; }

    public ProjectRecord Project { get; set; } = new();

    public ProgressSummary Progress { get; set; } = new();

    public List<EventRecord> RecentEvents { get; set; } = [];

    public List<EventRecord> PendingUpdates { get; set; } = [];
}

public sealed class AssignmentPayload
{
    public Int64 Revision { get; set; }

    public String ProjectId { get; set; } = String.Empty;

    public Int64 ProjectVersion { get; set; }

    public AssignmentRecord Assignment { get; set; } = new();

    public Double AssignmentCompletionPercent { get; set; }

    public ProgressSummary ProjectProgress { get; set; } = new();

    public List<EventRecord> PendingUpdates { get; set; } = [];
}

public sealed class PromptPayload
{
    public Int64 Revision { get; set; }

    public String ProjectId { get; set; } = String.Empty;

    public Int64 ProjectVersion { get; set; }

    public PromptRecord Prompt { get; set; } = new();

    public List<EventRecord> PendingUpdates { get; set; } = [];
}

public sealed class NotePayload
{
    public Int64 Revision { get; set; }

    public String ProjectId { get; set; } = String.Empty;

    public String? AssignmentId { get; set; }

    public NoteRecord Note { get; set; } = new();

    public List<EventRecord> PendingUpdates { get; set; } = [];
}

public sealed class SemaphoreStatusPayload
{
    public Int64 Revision { get; set; }

    public String ProjectId { get; set; } = String.Empty;

    public Int32 MaxConcurrentAgents { get; set; }

    public Int32 ActiveCount { get; set; }

    public Int32 AvailablePermits { get; set; }

    public List<SemaphoreSlotRecord> ActiveSlots { get; set; } = [];

    public List<AssignmentLeaseSummary> LeasedAssignments { get; set; } = [];

    public List<EventRecord> PendingUpdates { get; set; } = [];
}

public sealed class SemaphoreAcquirePayload
{
    public Int64 Revision { get; set; }

    public String ProjectId { get; set; } = String.Empty;

    public SemaphoreSlotRecord Slot { get; set; } = new();

    public Int32 AvailablePermits { get; set; }

    public List<EventRecord> PendingUpdates { get; set; } = [];
}

public sealed class SemaphoreReleasePayload
{
    public Int64 Revision { get; set; }

    public String ProjectId { get; set; } = String.Empty;

    public Boolean SlotReleased { get; set; }

    public List<String> ReleasedAssignmentIds { get; set; } = [];

    public Int32 AvailablePermits { get; set; }

    public List<EventRecord> PendingUpdates { get; set; } = [];
}

public sealed class AssignmentLeaseSummary
{
    public String AssignmentId { get; set; } = String.Empty;

    public String Title { get; set; } = String.Empty;

    public String HolderAgentId { get; set; } = String.Empty;

    public String HolderModel { get; set; } = String.Empty;

    public DateTimeOffset ExpiresAtUtc { get; set; }
}

public sealed class DeletePayload
{
    public Int64 Revision { get; set; }

    public Boolean Deleted { get; set; }

    public String Id { get; set; } = String.Empty;

    public List<EventRecord> PendingUpdates { get; set; } = [];
}

public sealed class UpdatesPayload
{
    public Int64 Revision { get; set; }

    public Int64 FromRevision { get; set; }

    public String? ProjectId { get; set; }

    public String? AgentId { get; set; }

    public List<EventRecord> Events { get; set; } = [];
}

public sealed class ErrorPayload
{
    public String Code { get; set; } = String.Empty;

    public String Message { get; set; } = String.Empty;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Int64? CurrentVersion { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Int64? CurrentRevision { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public String? HolderAgentId { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? ExpiresAtUtc { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<EventRecord>? RecentEvents { get; set; }
}

public sealed class StepInput
{
    public String? Id { get; set; }

    public String Title { get; set; } = String.Empty;

    public String Details { get; set; } = String.Empty;

    public String Status { get; set; } = "pending";

    public Int32? Order { get; set; }
}
