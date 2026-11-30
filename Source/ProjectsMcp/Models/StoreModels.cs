namespace ProjectsMcp.Models;

public sealed class WorkspaceState
{
    public Int32 SchemaVersion { get; set; } = 1;

    public Int64 Revision { get; set; }

    public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;

    public List<ProjectRecord> Projects { get; set; } = [];

    public List<EventRecord> Events { get; set; } = [];

    public Dictionary<String, Int64> AgentCursors { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class ProjectRecord
{
    public String Id { get; set; } = String.Empty;

    public String Name { get; set; } = String.Empty;

    public String Description { get; set; } = String.Empty;

    public String Goal { get; set; } = String.Empty;

    public String RepositoryPath { get; set; } = String.Empty;

    public String Status { get; set; } = "active";

    public Int32 MaxConcurrentAgents { get; set; } = 4;

    public List<String> Constraints { get; set; } = [];

    public Dictionary<String, String> SharedState { get; set; } = new(StringComparer.Ordinal);

    public List<PromptRecord> Prompts { get; set; } = [];

    public List<AssignmentRecord> Assignments { get; set; } = [];

    public List<NoteRecord> Notes { get; set; } = [];

    public List<SemaphoreSlotRecord> ActiveSlots { get; set; } = [];

    public Int64 Version { get; set; } = 1;

    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;

    public String UpdatedBy { get; set; } = "system";
}

public sealed class PromptRecord
{
    public String Id { get; set; } = String.Empty;

    public String Title { get; set; } = String.Empty;

    public String Role { get; set; } = "instruction";

    public String TargetModel { get; set; } = "any";

    public String Content { get; set; } = String.Empty;

    public List<String> Tags { get; set; } = [];

    public Int64 Version { get; set; } = 1;

    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;

    public String UpdatedBy { get; set; } = "system";
}

public sealed class AssignmentRecord
{
    public String Id { get; set; } = String.Empty;

    public String Title { get; set; } = String.Empty;

    public String Description { get; set; } = String.Empty;

    public String Status { get; set; } = "pending";

    public String Priority { get; set; } = "normal";

    public String PreferredModel { get; set; } = "any";

    public List<String> DependsOn { get; set; } = [];

    public List<StepRecord> Steps { get; set; } = [];

    public List<NoteRecord> Notes { get; set; } = [];

    public LeaseRecord? Lease { get; set; }

    public Int64 Version { get; set; } = 1;

    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;

    public String UpdatedBy { get; set; } = "system";
}

public sealed class StepRecord
{
    public String Id { get; set; } = String.Empty;

    public Int32 Order { get; set; }

    public String Title { get; set; } = String.Empty;

    public String Details { get; set; } = String.Empty;

    public String Status { get; set; } = "pending";

    public String? CompletedBy { get; set; }

    public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class NoteRecord
{
    public String Id { get; set; } = String.Empty;

    public String Kind { get; set; } = "progress";

    public String Author { get; set; } = "system";

    public String Content { get; set; } = String.Empty;

    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class LeaseRecord
{
    public String Token { get; set; } = String.Empty;

    public String HolderAgentId { get; set; } = String.Empty;

    public String HolderModel { get; set; } = String.Empty;

    public DateTimeOffset AcquiredAtUtc { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset ExpiresAtUtc { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class SemaphoreSlotRecord
{
    public String Token { get; set; } = String.Empty;

    public String AgentId { get; set; } = String.Empty;

    public String Model { get; set; } = String.Empty;

    public String Purpose { get; set; } = String.Empty;

    public List<String> LockedScopes { get; set; } = [];

    public DateTimeOffset AcquiredAtUtc { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset ExpiresAtUtc { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class EventRecord
{
    public Int64 Revision { get; set; }

    public DateTimeOffset TimestampUtc { get; set; } = DateTimeOffset.UtcNow;

    public String ProjectId { get; set; } = String.Empty;

    public String? AssignmentId { get; set; }

    public String Actor { get; set; } = "system";

    public String EventType { get; set; } = String.Empty;

    public String Summary { get; set; } = String.Empty;
}
