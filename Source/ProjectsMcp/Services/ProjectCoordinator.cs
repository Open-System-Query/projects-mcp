using System.Globalization;
using System.Text;
using ProjectsMcp.Models;
using ProjectsMcp.Storage;

namespace ProjectsMcp.Services;

public sealed class ProjectCoordinator
{
    private const Int32 DefaultLeaseMinutes = 15;
    private const Int32 MinLeaseMinutes = 1;
    private const Int32 MaxLeaseMinutes = 1440;
    private const Int32 MinConcurrentAgents = 1;
    private const Int32 MaxConcurrentAgents = 64;

    private static readonly HashSet<String> ValidProjectStatuses = new(StringComparer.OrdinalIgnoreCase)
    {
        "active",
        "paused",
        "completed",
        "archived"
    };

    private static readonly HashSet<String> ValidAssignmentStatuses = new(StringComparer.OrdinalIgnoreCase)
    {
        "pending",
        "in_progress",
        "blocked",
        "in_review",
        "completed",
        "cancelled"
    };

    private static readonly HashSet<String> ValidPriorities = new(StringComparer.OrdinalIgnoreCase)
    {
        "low",
        "normal",
        "high",
        "critical"
    };

    private static readonly HashSet<String> ValidStepStatuses = new(StringComparer.OrdinalIgnoreCase)
    {
        "pending",
        "in_progress",
        "completed",
        "skipped",
        "blocked"
    };

    private static readonly HashSet<String> ValidNoteKinds = new(StringComparer.OrdinalIgnoreCase)
    {
        "handoff",
        "decision",
        "progress",
        "blocker",
        "review"
    };

    private readonly ProjectStore _store;

    public ProjectCoordinator(ProjectStore store)
    {
        _store = store;
    }

    public HealthResponse GetHealth()
    {
        return _store.ExecuteRead(state => new HealthResponse
        {
            Status = "ok",
            Server = "projects-mcp",
            Version = "1.0.0",
            Revision = state.Revision,
            Projects = state.Projects.Count
        });
    }

    public ProjectListPayload ListProjects(String? statusFilter)
    {
        String? normalizedStatus = String.IsNullOrWhiteSpace(statusFilter)
            ? null
            : ValidateEnum(statusFilter, ValidProjectStatuses, "status");

        return _store.ExecuteRead(state =>
        {
            List<ProjectSummary> summaries = [];
            foreach (ProjectRecord project in state.Projects)
            {
                if (normalizedStatus is not null
                    && !String.Equals(project.Status, normalizedStatus, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                summaries.Add(BuildProjectSummary(project));
            }

            summaries.Sort((ProjectSummary left, ProjectSummary right) =>
                right.UpdatedAtUtc.CompareTo(left.UpdatedAtUtc));

            return new ProjectListPayload
            {
                Revision = state.Revision,
                Projects = summaries
            };
        });
    }

    public ProjectDetailPayload CreateProject(
        String? id,
        String name,
        String? description,
        String? goal,
        String? repositoryPath,
        Int32? maxConcurrentAgents,
        List<String>? constraints,
        Dictionary<String, String>? sharedState,
        String? actor)
    {
        String cleanName = RequireNonEmpty(name, "name");
        String actorName = NormalizeActor(actor);
        Int32 capacity = ValidateCapacity(maxConcurrentAgents ?? 4);

        return _store.ExecuteWrite(state =>
        {
            String projectId = String.IsNullOrWhiteSpace(id)
                ? GenerateUniqueSlug(cleanName, candidate => state.Projects.Any(p => String.Equals(p.Id, candidate, StringComparison.OrdinalIgnoreCase)))
                : NormalizeSlug(id, "id");

            if (state.Projects.Any(p => String.Equals(p.Id, projectId, StringComparison.OrdinalIgnoreCase)))
            {
                throw new StoreException("project_exists", $"Project '{projectId}' already exists.");
            }

            DateTimeOffset nowUtc = DateTimeOffset.UtcNow;
            ProjectRecord project = new()
            {
                Id = projectId,
                Name = cleanName,
                Description = description?.Trim() ?? String.Empty,
                Goal = goal?.Trim() ?? String.Empty,
                RepositoryPath = repositoryPath?.Trim() ?? String.Empty,
                Status = "active",
                MaxConcurrentAgents = capacity,
                Constraints = CleanStringList(constraints),
                SharedState = CleanStringMap(sharedState),
                Version = 1,
                CreatedAtUtc = nowUtc,
                UpdatedAtUtc = nowUtc,
                UpdatedBy = actorName
            };

            state.Projects.Add(project);
            RecordEvent(state, project.Id, null, actorName, "project_created", $"Created project '{project.Name}' ({project.Id}).");
            AdvanceCursorIfNamed(state, project.Id, actor);

            return BuildProjectDetail(state, project, 25, []);
        });
    }

    public ProjectDetailPayload GetProject(
        String projectId,
        String? agentId,
        Int32 recentEventLimit,
        Boolean acknowledgeUpdates)
    {
        String cleanProjectId = RequireNonEmpty(projectId, "projectId");
        Int32 limit = Math.Clamp(recentEventLimit <= 0 ? 25 : recentEventLimit, 1, 200);

        if (acknowledgeUpdates && !String.IsNullOrWhiteSpace(agentId))
        {
            return _store.ExecuteWrite(state =>
            {
                ProjectRecord project = FindProject(state, cleanProjectId);
                List<EventRecord> pendingUpdates = CollectPendingUpdates(state, project.Id, agentId);
                AdvanceCursorIfNamed(state, project.Id, agentId);
                return BuildProjectDetail(state, project, limit, pendingUpdates);
            });
        }

        return _store.ExecuteRead(state =>
        {
            ProjectRecord project = FindProject(state, cleanProjectId);
            List<EventRecord> pendingUpdates = CollectPendingUpdates(state, project.Id, agentId);
            return BuildProjectDetail(state, project, limit, pendingUpdates);
        });
    }

    public ProjectDetailPayload UpdateProject(
        String projectId,
        String? name,
        String? description,
        String? goal,
        String? repositoryPath,
        String? status,
        Int32? maxConcurrentAgents,
        List<String>? constraints,
        Dictionary<String, String>? setState,
        List<String>? removeStateKeys,
        Int64? expectedVersion,
        String? actor)
    {
        String cleanProjectId = RequireNonEmpty(projectId, "projectId");
        String actorName = NormalizeActor(actor);
        String? validatedStatus = status is null ? null : ValidateEnum(status, ValidProjectStatuses, "status");
        Int32? validatedCapacity = maxConcurrentAgents.HasValue ? ValidateCapacity(maxConcurrentAgents.Value) : null;

        return _store.ExecuteWrite(state =>
        {
            ProjectRecord project = FindProject(state, cleanProjectId);
            List<EventRecord> pendingUpdates = CollectPendingUpdates(state, project.Id, actor);

            if (expectedVersion.HasValue && project.Version != expectedVersion.Value)
            {
                throw new StoreException(
                    "version_conflict",
                    $"Project '{project.Id}' is at version {project.Version}, expected {expectedVersion.Value}.",
                    currentVersion: project.Version,
                    currentRevision: state.Revision,
                    recentEvents: GetRecentProjectEvents(state, project.Id, 15));
            }

            if (validatedCapacity.HasValue && validatedCapacity.Value < project.ActiveSlots.Count)
            {
                throw new StoreException(
                    "capacity_below_active",
                    $"Cannot set maxConcurrentAgents to {validatedCapacity.Value} while {project.ActiveSlots.Count} agents hold active slots.");
            }

            List<String> changes = [];

            if (name is not null)
            {
                project.Name = RequireNonEmpty(name, "name");
                changes.Add("name");
            }

            if (description is not null)
            {
                project.Description = description.Trim();
                changes.Add("description");
            }

            if (goal is not null)
            {
                project.Goal = goal.Trim();
                changes.Add("goal");
            }

            if (repositoryPath is not null)
            {
                project.RepositoryPath = repositoryPath.Trim();
                changes.Add("repositoryPath");
            }

            if (validatedStatus is not null)
            {
                project.Status = validatedStatus;
                changes.Add($"status={validatedStatus}");
            }

            if (validatedCapacity.HasValue)
            {
                project.MaxConcurrentAgents = validatedCapacity.Value;
                changes.Add($"maxConcurrentAgents={validatedCapacity.Value}");
            }

            if (constraints is not null)
            {
                project.Constraints = CleanStringList(constraints);
                changes.Add("constraints");
            }

            if (setState is not null)
            {
                foreach (KeyValuePair<String, String> entry in setState)
                {
                    if (!String.IsNullOrWhiteSpace(entry.Key))
                    {
                        project.SharedState[entry.Key.Trim()] = entry.Value ?? String.Empty;
                    }
                }

                changes.Add("sharedState");
            }

            if (removeStateKeys is not null)
            {
                foreach (String key in removeStateKeys)
                {
                    if (!String.IsNullOrWhiteSpace(key))
                    {
                        project.SharedState.Remove(key.Trim());
                    }
                }

                if (!changes.Contains("sharedState", StringComparer.Ordinal))
                {
                    changes.Add("sharedState");
                }
            }

            project.Version++;
            project.UpdatedAtUtc = DateTimeOffset.UtcNow;
            project.UpdatedBy = actorName;

            String summary = changes.Count == 0
                ? $"Touched project '{project.Id}'."
                : $"Updated project '{project.Id}': {String.Join(", ", changes)}.";

            RecordEvent(state, project.Id, null, actorName, "project_updated", summary);
            AdvanceCursorIfNamed(state, project.Id, actor);

            return BuildProjectDetail(state, project, 25, pendingUpdates);
        });
    }

    public DeletePayload DeleteProject(String projectId, String? actor)
    {
        String cleanProjectId = RequireNonEmpty(projectId, "projectId");
        String actorName = NormalizeActor(actor);

        return _store.ExecuteWrite(state =>
        {
            ProjectRecord project = FindProject(state, cleanProjectId);
            state.Projects.Remove(project);
            RecordEvent(state, project.Id, null, actorName, "project_deleted", $"Deleted project '{project.Name}' ({project.Id}).");

            return new DeletePayload
            {
                Revision = state.Revision,
                Deleted = true,
                Id = project.Id,
                PendingUpdates = []
            };
        });
    }

    public SemaphoreAcquirePayload AcquireSemaphore(
        String projectId,
        String agentId,
        String? model,
        String? purpose,
        List<String>? scopes,
        Int32? leaseMinutes)
    {
        String cleanProjectId = RequireNonEmpty(projectId, "projectId");
        String cleanAgentId = RequireNonEmpty(agentId, "agentId");
        Int32 ttlMinutes = ValidateLeaseMinutes(leaseMinutes);
        List<String> normalizedScopes = NormalizeScopes(scopes);

        return _store.ExecuteWrite(state =>
        {
            ProjectRecord project = FindProject(state, cleanProjectId);
            List<EventRecord> pendingUpdates = CollectPendingUpdates(state, project.Id, cleanAgentId);

            foreach (SemaphoreSlotRecord existingSlot in project.ActiveSlots)
            {
                if (String.Equals(existingSlot.AgentId, cleanAgentId, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                String? conflictingScope = FindOverlappingScope(existingSlot.LockedScopes, normalizedScopes);
                if (conflictingScope is not null)
                {
                    throw new StoreException(
                        "scope_conflict",
                        $"Scope '{conflictingScope}' conflicts with an active lock held by '{existingSlot.AgentId}'.",
                        currentRevision: state.Revision,
                        holderAgentId: existingSlot.AgentId,
                        expiresAtUtc: existingSlot.ExpiresAtUtc,
                        recentEvents: GetRecentProjectEvents(state, project.Id, 10));
                }
            }

            SemaphoreSlotRecord? slot = project.ActiveSlots.FirstOrDefault(
                s => String.Equals(s.AgentId, cleanAgentId, StringComparison.OrdinalIgnoreCase));

            DateTimeOffset nowUtc = DateTimeOffset.UtcNow;
            DateTimeOffset expiresAtUtc = nowUtc.AddMinutes(ttlMinutes);

            if (slot is null)
            {
                if (project.ActiveSlots.Count >= project.MaxConcurrentAgents)
                {
                    SemaphoreSlotRecord earliestExpiry = project.ActiveSlots
                        .OrderBy(s => s.ExpiresAtUtc)
                        .First();

                    throw new StoreException(
                        "semaphore_full",
                        $"Project '{project.Id}' reached its concurrency limit ({project.MaxConcurrentAgents}/{project.MaxConcurrentAgents}).",
                        currentRevision: state.Revision,
                        holderAgentId: earliestExpiry.AgentId,
                        expiresAtUtc: earliestExpiry.ExpiresAtUtc,
                        recentEvents: GetRecentProjectEvents(state, project.Id, 10));
                }

                slot = new SemaphoreSlotRecord
                {
                    Token = Guid.NewGuid().ToString("N"),
                    AgentId = cleanAgentId,
                    Model = String.IsNullOrWhiteSpace(model) ? "unknown" : model.Trim(),
                    Purpose = purpose?.Trim() ?? String.Empty,
                    LockedScopes = normalizedScopes,
                    AcquiredAtUtc = nowUtc,
                    ExpiresAtUtc = expiresAtUtc
                };

                project.ActiveSlots.Add(slot);
                RecordEvent(state, project.Id, null, cleanAgentId, "semaphore_acquired", FormatSlotEvent("Acquired", slot));
            }
            else
            {
                if (!String.IsNullOrWhiteSpace(model))
                {
                    slot.Model = model.Trim();
                }

                if (purpose is not null)
                {
                    slot.Purpose = purpose.Trim();
                }

                if (scopes is not null)
                {
                    slot.LockedScopes = normalizedScopes;
                }

                slot.ExpiresAtUtc = expiresAtUtc;
                RecordEvent(state, project.Id, null, cleanAgentId, "semaphore_renewed", FormatSlotEvent("Renewed", slot));
            }

            AdvanceCursorIfNamed(state, project.Id, cleanAgentId);

            return new SemaphoreAcquirePayload
            {
                Revision = state.Revision,
                ProjectId = project.Id,
                Slot = slot,
                AvailablePermits = Math.Max(0, project.MaxConcurrentAgents - project.ActiveSlots.Count),
                PendingUpdates = pendingUpdates
            };
        });
    }

    public SemaphoreStatusPayload RenewSemaphore(
        String projectId,
        String agentId,
        String? assignmentId,
        Int32? leaseMinutes)
    {
        String cleanProjectId = RequireNonEmpty(projectId, "projectId");
        String cleanAgentId = RequireNonEmpty(agentId, "agentId");
        Int32 ttlMinutes = ValidateLeaseMinutes(leaseMinutes);

        return _store.ExecuteWrite(state =>
        {
            ProjectRecord project = FindProject(state, cleanProjectId);
            List<EventRecord> pendingUpdates = CollectPendingUpdates(state, project.Id, cleanAgentId);
            DateTimeOffset expiresAtUtc = DateTimeOffset.UtcNow.AddMinutes(ttlMinutes);
            Boolean renewedAnything = false;

            SemaphoreSlotRecord? slot = project.ActiveSlots.FirstOrDefault(
                s => String.Equals(s.AgentId, cleanAgentId, StringComparison.OrdinalIgnoreCase));

            if (slot is not null)
            {
                slot.ExpiresAtUtc = expiresAtUtc;
                renewedAnything = true;
            }

            if (!String.IsNullOrWhiteSpace(assignmentId))
            {
                AssignmentRecord assignment = FindAssignment(project, assignmentId);
                if (assignment.Lease is null || !String.Equals(assignment.Lease.HolderAgentId, cleanAgentId, StringComparison.OrdinalIgnoreCase))
                {
                    throw new StoreException(
                        "lease_not_held",
                        $"Agent '{cleanAgentId}' does not hold the lease for assignment '{assignment.Id}'.",
                        holderAgentId: assignment.Lease?.HolderAgentId,
                        expiresAtUtc: assignment.Lease?.ExpiresAtUtc);
                }

                assignment.Lease.ExpiresAtUtc = expiresAtUtc;
                renewedAnything = true;
            }
            else
            {
                foreach (AssignmentRecord assignment in project.Assignments)
                {
                    if (assignment.Lease is not null
                        && String.Equals(assignment.Lease.HolderAgentId, cleanAgentId, StringComparison.OrdinalIgnoreCase))
                    {
                        assignment.Lease.ExpiresAtUtc = expiresAtUtc;
                        renewedAnything = true;
                    }
                }
            }

            if (!renewedAnything)
            {
                throw new StoreException(
                    "lease_not_held",
                    $"Agent '{cleanAgentId}' has no active semaphore slot or assignment lease on project '{project.Id}'.");
            }

            RecordEvent(state, project.Id, assignmentId, cleanAgentId, "lease_renewed", $"Renewed leases for '{cleanAgentId}' until {expiresAtUtc:O}.");
            AdvanceCursorIfNamed(state, project.Id, cleanAgentId);

            return BuildSemaphoreStatus(state, project, pendingUpdates);
        });
    }

    public SemaphoreReleasePayload ReleaseSemaphore(
        String projectId,
        String agentId,
        Boolean releaseAssignments)
    {
        String cleanProjectId = RequireNonEmpty(projectId, "projectId");
        String cleanAgentId = RequireNonEmpty(agentId, "agentId");

        return _store.ExecuteWrite(state =>
        {
            ProjectRecord project = FindProject(state, cleanProjectId);
            List<EventRecord> pendingUpdates = CollectPendingUpdates(state, project.Id, cleanAgentId);

            Int32 removedSlots = project.ActiveSlots.RemoveAll(
                s => String.Equals(s.AgentId, cleanAgentId, StringComparison.OrdinalIgnoreCase));

            List<String> releasedAssignmentIds = [];
            if (releaseAssignments)
            {
                DateTimeOffset nowUtc = DateTimeOffset.UtcNow;
                foreach (AssignmentRecord assignment in project.Assignments)
                {
                    if (assignment.Lease is not null
                        && String.Equals(assignment.Lease.HolderAgentId, cleanAgentId, StringComparison.OrdinalIgnoreCase))
                    {
                        assignment.Lease = null;
                        assignment.Version++;
                        assignment.UpdatedAtUtc = nowUtc;
                        assignment.UpdatedBy = cleanAgentId;
                        releasedAssignmentIds.Add(assignment.Id);
                    }
                }
            }

            if (removedSlots > 0 || releasedAssignmentIds.Count > 0)
            {
                RecordEvent(
                    state,
                    project.Id,
                    null,
                    cleanAgentId,
                    "semaphore_released",
                    $"Agent '{cleanAgentId}' released semaphore slot (released assignments: {releasedAssignmentIds.Count}).");
            }

            AdvanceCursorIfNamed(state, project.Id, cleanAgentId);

            return new SemaphoreReleasePayload
            {
                Revision = state.Revision,
                ProjectId = project.Id,
                SlotReleased = removedSlots > 0,
                ReleasedAssignmentIds = releasedAssignmentIds,
                AvailablePermits = Math.Max(0, project.MaxConcurrentAgents - project.ActiveSlots.Count),
                PendingUpdates = pendingUpdates
            };
        });
    }

    public SemaphoreStatusPayload GetSemaphoreStatus(String projectId, String? agentId)
    {
        String cleanProjectId = RequireNonEmpty(projectId, "projectId");

        return _store.ExecuteRead(state =>
        {
            ProjectRecord project = FindProject(state, cleanProjectId);
            List<EventRecord> pendingUpdates = CollectPendingUpdates(state, project.Id, agentId);
            return BuildSemaphoreStatus(state, project, pendingUpdates);
        });
    }

    public AssignmentPayload CreateAssignment(
        String projectId,
        String? assignmentId,
        String title,
        String? description,
        String? priority,
        String? preferredModel,
        List<String>? dependsOn,
        List<StepInput>? steps,
        String? actor)
    {
        String cleanProjectId = RequireNonEmpty(projectId, "projectId");
        String cleanTitle = RequireNonEmpty(title, "title");
        String cleanPriority = ValidateEnum(priority ?? "normal", ValidPriorities, "priority");
        String actorName = NormalizeActor(actor);

        return _store.ExecuteWrite(state =>
        {
            ProjectRecord project = FindProject(state, cleanProjectId);
            List<EventRecord> pendingUpdates = CollectPendingUpdates(state, project.Id, actor);

            String resolvedId = String.IsNullOrWhiteSpace(assignmentId)
                ? GenerateUniqueSlug(cleanTitle, candidate => project.Assignments.Any(a => String.Equals(a.Id, candidate, StringComparison.OrdinalIgnoreCase)))
                : NormalizeSlug(assignmentId, "assignmentId");

            if (project.Assignments.Any(a => String.Equals(a.Id, resolvedId, StringComparison.OrdinalIgnoreCase)))
            {
                throw new StoreException("assignment_exists", $"Assignment '{resolvedId}' already exists in project '{project.Id}'.");
            }

            List<String> cleanDeps = CleanStringList(dependsOn);
            foreach (String dependencyId in cleanDeps)
            {
                if (!project.Assignments.Any(a => String.Equals(a.Id, dependencyId, StringComparison.OrdinalIgnoreCase)))
                {
                    throw new StoreException("dependency_not_found", $"Dependency assignment '{dependencyId}' does not exist in project '{project.Id}'.");
                }
            }

            DateTimeOffset nowUtc = DateTimeOffset.UtcNow;
            List<StepRecord> createdSteps = [];
            if (steps is not null)
            {
                Int32 orderCounter = 1;
                foreach (StepInput stepInput in steps)
                {
                    String stepTitle = RequireNonEmpty(stepInput.Title, "step.title");
                    String stepStatus = ValidateEnum(stepInput.Status ?? "pending", ValidStepStatuses, "step.status");
                    String stepId = String.IsNullOrWhiteSpace(stepInput.Id)
                        ? $"step-{orderCounter}"
                        : NormalizeSlug(stepInput.Id, "step.id");

                    createdSteps.Add(new StepRecord
                    {
                        Id = stepId,
                        Order = stepInput.Order ?? orderCounter,
                        Title = stepTitle,
                        Details = stepInput.Details?.Trim() ?? String.Empty,
                        Status = stepStatus,
                        CompletedBy = String.Equals(stepStatus, "completed", StringComparison.OrdinalIgnoreCase) ? actorName : null,
                        UpdatedAtUtc = nowUtc
                    });

                    orderCounter++;
                }

                createdSteps.Sort((StepRecord left, StepRecord right) => left.Order.CompareTo(right.Order));
            }

            AssignmentRecord assignment = new()
            {
                Id = resolvedId,
                Title = cleanTitle,
                Description = description?.Trim() ?? String.Empty,
                Status = "pending",
                Priority = cleanPriority,
                PreferredModel = String.IsNullOrWhiteSpace(preferredModel) ? "any" : preferredModel.Trim(),
                DependsOn = cleanDeps,
                Steps = createdSteps,
                Version = 1,
                CreatedAtUtc = nowUtc,
                UpdatedAtUtc = nowUtc,
                UpdatedBy = actorName
            };

            project.Assignments.Add(assignment);
            project.Version++;
            project.UpdatedAtUtc = nowUtc;
            project.UpdatedBy = actorName;

            RecordEvent(state, project.Id, assignment.Id, actorName, "assignment_created", $"Created assignment '{assignment.Title}' ({assignment.Id}) with {assignment.Steps.Count} step(s).");
            AdvanceCursorIfNamed(state, project.Id, actor);

            return BuildAssignmentPayload(state, project, assignment, pendingUpdates);
        });
    }

    public AssignmentPayload UpdateAssignment(
        String projectId,
        String assignmentId,
        String? title,
        String? description,
        String? status,
        String? priority,
        String? preferredModel,
        List<String>? dependsOn,
        Int64? expectedVersion,
        String? agentId)
    {
        String cleanProjectId = RequireNonEmpty(projectId, "projectId");
        String cleanAssignmentId = RequireNonEmpty(assignmentId, "assignmentId");
        String actorName = NormalizeActor(agentId);
        String? validatedStatus = status is null ? null : ValidateEnum(status, ValidAssignmentStatuses, "status");
        String? validatedPriority = priority is null ? null : ValidateEnum(priority, ValidPriorities, "priority");

        return _store.ExecuteWrite(state =>
        {
            ProjectRecord project = FindProject(state, cleanProjectId);
            AssignmentRecord assignment = FindAssignment(project, cleanAssignmentId);
            List<EventRecord> pendingUpdates = CollectPendingUpdates(state, project.Id, agentId);

            EnsureLeaseOwnerOrFree(state, project, assignment, agentId);

            if (expectedVersion.HasValue && assignment.Version != expectedVersion.Value)
            {
                throw new StoreException(
                    "version_conflict",
                    $"Assignment '{assignment.Id}' is at version {assignment.Version}, expected {expectedVersion.Value}.",
                    currentVersion: assignment.Version,
                    currentRevision: state.Revision,
                    recentEvents: GetRecentProjectEvents(state, project.Id, 15));
            }

            List<String> changes = [];

            if (title is not null)
            {
                assignment.Title = RequireNonEmpty(title, "title");
                changes.Add("title");
            }

            if (description is not null)
            {
                assignment.Description = description.Trim();
                changes.Add("description");
            }

            if (validatedStatus is not null)
            {
                assignment.Status = validatedStatus;
                changes.Add($"status={validatedStatus}");
            }

            if (validatedPriority is not null)
            {
                assignment.Priority = validatedPriority;
                changes.Add($"priority={validatedPriority}");
            }

            if (preferredModel is not null)
            {
                assignment.PreferredModel = String.IsNullOrWhiteSpace(preferredModel) ? "any" : preferredModel.Trim();
                changes.Add($"preferredModel={assignment.PreferredModel}");
            }

            if (dependsOn is not null)
            {
                List<String> cleanDeps = CleanStringList(dependsOn);
                foreach (String dependencyId in cleanDeps)
                {
                    if (String.Equals(dependencyId, assignment.Id, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new StoreException("invalid_dependency", "An assignment cannot depend on itself.");
                    }

                    if (!project.Assignments.Any(a => String.Equals(a.Id, dependencyId, StringComparison.OrdinalIgnoreCase)))
                    {
                        throw new StoreException("dependency_not_found", $"Dependency assignment '{dependencyId}' does not exist in project '{project.Id}'.");
                    }
                }

                assignment.DependsOn = cleanDeps;
                changes.Add("dependsOn");
            }

            DateTimeOffset nowUtc = DateTimeOffset.UtcNow;
            assignment.Version++;
            assignment.UpdatedAtUtc = nowUtc;
            assignment.UpdatedBy = actorName;
            project.Version++;
            project.UpdatedAtUtc = nowUtc;
            project.UpdatedBy = actorName;

            String summary = changes.Count == 0
                ? $"Updated assignment '{assignment.Id}'."
                : $"Updated assignment '{assignment.Id}': {String.Join(", ", changes)}.";

            RecordEvent(state, project.Id, assignment.Id, actorName, "assignment_updated", summary);
            AdvanceCursorIfNamed(state, project.Id, agentId);

            return BuildAssignmentPayload(state, project, assignment, pendingUpdates);
        });
    }

    public AssignmentPayload ClaimAssignment(
        String projectId,
        String assignmentId,
        String agentId,
        String? model,
        Int32? leaseMinutes,
        Boolean force,
        Boolean ignoreDependencies)
    {
        String cleanProjectId = RequireNonEmpty(projectId, "projectId");
        String cleanAssignmentId = RequireNonEmpty(assignmentId, "assignmentId");
        String cleanAgentId = RequireNonEmpty(agentId, "agentId");
        Int32 ttlMinutes = ValidateLeaseMinutes(leaseMinutes);

        return _store.ExecuteWrite(state =>
        {
            ProjectRecord project = FindProject(state, cleanProjectId);
            AssignmentRecord assignment = FindAssignment(project, cleanAssignmentId);
            List<EventRecord> pendingUpdates = CollectPendingUpdates(state, project.Id, cleanAgentId);

            if (!ignoreDependencies)
            {
                List<String> unmetDependencies = [];
                foreach (String dependencyId in assignment.DependsOn)
                {
                    AssignmentRecord? dependency = project.Assignments.FirstOrDefault(
                        a => String.Equals(a.Id, dependencyId, StringComparison.OrdinalIgnoreCase));
                    if (dependency is not null && !String.Equals(dependency.Status, "completed", StringComparison.OrdinalIgnoreCase))
                    {
                        unmetDependencies.Add($"{dependency.Id} ({dependency.Status})");
                    }
                }

                if (unmetDependencies.Count > 0)
                {
                    throw new StoreException(
                        "unmet_dependencies",
                        $"Assignment '{assignment.Id}' has unmet dependencies: {String.Join(", ", unmetDependencies)}.",
                        currentVersion: assignment.Version,
                        currentRevision: state.Revision);
                }
            }

            if (assignment.Lease is not null
                && !String.Equals(assignment.Lease.HolderAgentId, cleanAgentId, StringComparison.OrdinalIgnoreCase)
                && !force)
            {
                throw new StoreException(
                    "assignment_locked",
                    $"Assignment '{assignment.Id}' is currently leased by '{assignment.Lease.HolderAgentId}' ({assignment.Lease.HolderModel}) until {assignment.Lease.ExpiresAtUtc:O}.",
                    currentVersion: assignment.Version,
                    currentRevision: state.Revision,
                    holderAgentId: assignment.Lease.HolderAgentId,
                    expiresAtUtc: assignment.Lease.ExpiresAtUtc,
                    recentEvents: GetRecentProjectEvents(state, project.Id, 10));
            }

            DateTimeOffset nowUtc = DateTimeOffset.UtcNow;
            DateTimeOffset expiresAtUtc = nowUtc.AddMinutes(ttlMinutes);
            String cleanModel = String.IsNullOrWhiteSpace(model) ? "unknown" : model.Trim();

            SemaphoreSlotRecord? existingSlot = project.ActiveSlots.FirstOrDefault(
                s => String.Equals(s.AgentId, cleanAgentId, StringComparison.OrdinalIgnoreCase));

            if (existingSlot is null)
            {
                if (project.ActiveSlots.Count >= project.MaxConcurrentAgents)
                {
                    SemaphoreSlotRecord earliestExpiry = project.ActiveSlots
                        .OrderBy(s => s.ExpiresAtUtc)
                        .First();

                    throw new StoreException(
                        "semaphore_full",
                        $"Project '{project.Id}' reached its concurrency limit ({project.MaxConcurrentAgents}/{project.MaxConcurrentAgents}).",
                        currentRevision: state.Revision,
                        holderAgentId: earliestExpiry.AgentId,
                        expiresAtUtc: earliestExpiry.ExpiresAtUtc);
                }

                project.ActiveSlots.Add(new SemaphoreSlotRecord
                {
                    Token = Guid.NewGuid().ToString("N"),
                    AgentId = cleanAgentId,
                    Model = cleanModel,
                    Purpose = $"assignment:{assignment.Id}",
                    LockedScopes = [],
                    AcquiredAtUtc = nowUtc,
                    ExpiresAtUtc = expiresAtUtc
                });
            }
            else if (existingSlot.ExpiresAtUtc < expiresAtUtc)
            {
                existingSlot.ExpiresAtUtc = expiresAtUtc;
            }

            String? previousHolder = assignment.Lease?.HolderAgentId;
            assignment.Lease = new LeaseRecord
            {
                Token = Guid.NewGuid().ToString("N"),
                HolderAgentId = cleanAgentId,
                HolderModel = cleanModel,
                AcquiredAtUtc = nowUtc,
                ExpiresAtUtc = expiresAtUtc
            };

            if (String.Equals(assignment.Status, "pending", StringComparison.OrdinalIgnoreCase))
            {
                assignment.Status = "in_progress";
            }

            assignment.Version++;
            assignment.UpdatedAtUtc = nowUtc;
            assignment.UpdatedBy = cleanAgentId;
            project.Version++;
            project.UpdatedAtUtc = nowUtc;
            project.UpdatedBy = cleanAgentId;

            String eventSummary = force && previousHolder is not null && !String.Equals(previousHolder, cleanAgentId, StringComparison.OrdinalIgnoreCase)
                ? $"Agent '{cleanAgentId}' ({cleanModel}) forcefully claimed assignment '{assignment.Title}' from '{previousHolder}'."
                : $"Agent '{cleanAgentId}' ({cleanModel}) claimed assignment '{assignment.Title}'.";

            RecordEvent(state, project.Id, assignment.Id, cleanAgentId, "assignment_claimed", eventSummary);
            AdvanceCursorIfNamed(state, project.Id, cleanAgentId);

            return BuildAssignmentPayload(state, project, assignment, pendingUpdates);
        });
    }

    public AssignmentPayload ReleaseAssignment(
        String projectId,
        String assignmentId,
        String agentId,
        String? nextStatus,
        String? handoffNote,
        Boolean force)
    {
        String cleanProjectId = RequireNonEmpty(projectId, "projectId");
        String cleanAssignmentId = RequireNonEmpty(assignmentId, "assignmentId");
        String cleanAgentId = RequireNonEmpty(agentId, "agentId");
        String? validatedStatus = nextStatus is null ? null : ValidateEnum(nextStatus, ValidAssignmentStatuses, "nextStatus");

        return _store.ExecuteWrite(state =>
        {
            ProjectRecord project = FindProject(state, cleanProjectId);
            AssignmentRecord assignment = FindAssignment(project, cleanAssignmentId);
            List<EventRecord> pendingUpdates = CollectPendingUpdates(state, project.Id, cleanAgentId);

            if (assignment.Lease is not null
                && !String.Equals(assignment.Lease.HolderAgentId, cleanAgentId, StringComparison.OrdinalIgnoreCase)
                && !force)
            {
                throw new StoreException(
                    "assignment_locked",
                    $"Assignment '{assignment.Id}' is leased by '{assignment.Lease.HolderAgentId}', not '{cleanAgentId}'.",
                    currentVersion: assignment.Version,
                    currentRevision: state.Revision,
                    holderAgentId: assignment.Lease.HolderAgentId,
                    expiresAtUtc: assignment.Lease.ExpiresAtUtc);
            }

            DateTimeOffset nowUtc = DateTimeOffset.UtcNow;
            assignment.Lease = null;

            if (validatedStatus is not null)
            {
                assignment.Status = validatedStatus;
            }

            if (!String.IsNullOrWhiteSpace(handoffNote))
            {
                assignment.Notes.Add(new NoteRecord
                {
                    Id = $"note-{Guid.NewGuid():N}"[..13],
                    Kind = "handoff",
                    Author = cleanAgentId,
                    Content = handoffNote.Trim(),
                    CreatedAtUtc = nowUtc
                });
            }

            assignment.Version++;
            assignment.UpdatedAtUtc = nowUtc;
            assignment.UpdatedBy = cleanAgentId;
            project.Version++;
            project.UpdatedAtUtc = nowUtc;
            project.UpdatedBy = cleanAgentId;

            String summary = $"Agent '{cleanAgentId}' released assignment '{assignment.Title}' (status: {assignment.Status}).";
            RecordEvent(state, project.Id, assignment.Id, cleanAgentId, "assignment_released", summary);
            AdvanceCursorIfNamed(state, project.Id, cleanAgentId);

            return BuildAssignmentPayload(state, project, assignment, pendingUpdates);
        });
    }

    public AssignmentPayload UpsertStep(
        String projectId,
        String assignmentId,
        String? stepId,
        String? title,
        String? details,
        String? status,
        Int32? order,
        String? agentId)
    {
        String cleanProjectId = RequireNonEmpty(projectId, "projectId");
        String cleanAssignmentId = RequireNonEmpty(assignmentId, "assignmentId");
        String actorName = NormalizeActor(agentId);
        String? validatedStatus = status is null ? null : ValidateEnum(status, ValidStepStatuses, "status");

        return _store.ExecuteWrite(state =>
        {
            ProjectRecord project = FindProject(state, cleanProjectId);
            AssignmentRecord assignment = FindAssignment(project, cleanAssignmentId);
            List<EventRecord> pendingUpdates = CollectPendingUpdates(state, project.Id, agentId);

            EnsureLeaseOwnerOrFree(state, project, assignment, agentId);

            DateTimeOffset nowUtc = DateTimeOffset.UtcNow;
            StepRecord? existing = String.IsNullOrWhiteSpace(stepId)
                ? null
                : assignment.Steps.FirstOrDefault(s => String.Equals(s.Id, stepId.Trim(), StringComparison.OrdinalIgnoreCase));

            String eventType;
            String summary;

            if (existing is null)
            {
                String stepTitle = RequireNonEmpty(title ?? String.Empty, "title");
                Int32 nextOrder = order ?? (assignment.Steps.Count == 0 ? 1 : assignment.Steps.Max(s => s.Order) + 1);
                String resolvedStepId = String.IsNullOrWhiteSpace(stepId)
                    ? GenerateUniqueSlug($"step-{nextOrder}", candidate => assignment.Steps.Any(s => String.Equals(s.Id, candidate, StringComparison.OrdinalIgnoreCase)))
                    : NormalizeSlug(stepId, "stepId");

                String initialStatus = validatedStatus ?? "pending";
                existing = new StepRecord
                {
                    Id = resolvedStepId,
                    Order = nextOrder,
                    Title = stepTitle,
                    Details = details?.Trim() ?? String.Empty,
                    Status = initialStatus,
                    CompletedBy = String.Equals(initialStatus, "completed", StringComparison.OrdinalIgnoreCase) ? actorName : null,
                    UpdatedAtUtc = nowUtc
                };

                assignment.Steps.Add(existing);
                eventType = "step_added";
                summary = $"Added step '{existing.Title}' ({existing.Id}) to assignment '{assignment.Id}'.";
            }
            else
            {
                if (title is not null)
                {
                    existing.Title = RequireNonEmpty(title, "title");
                }

                if (details is not null)
                {
                    existing.Details = details.Trim();
                }

                if (order.HasValue)
                {
                    existing.Order = order.Value;
                }

                if (validatedStatus is not null)
                {
                    existing.Status = validatedStatus;
                    existing.CompletedBy = String.Equals(validatedStatus, "completed", StringComparison.OrdinalIgnoreCase)
                        ? actorName
                        : null;
                }

                existing.UpdatedAtUtc = nowUtc;
                eventType = "step_updated";
                summary = $"Updated step '{existing.Title}' ({existing.Id}) in assignment '{assignment.Id}' -> {existing.Status}.";
            }

            assignment.Steps.Sort((StepRecord left, StepRecord right) => left.Order.CompareTo(right.Order));
            assignment.Version++;
            assignment.UpdatedAtUtc = nowUtc;
            assignment.UpdatedBy = actorName;
            project.Version++;
            project.UpdatedAtUtc = nowUtc;
            project.UpdatedBy = actorName;

            RecordEvent(state, project.Id, assignment.Id, actorName, eventType, summary);
            AdvanceCursorIfNamed(state, project.Id, agentId);

            return BuildAssignmentPayload(state, project, assignment, pendingUpdates);
        });
    }

    public PromptPayload UpsertPrompt(
        String projectId,
        String? promptId,
        String? title,
        String? role,
        String? targetModel,
        String? content,
        List<String>? tags,
        Int64? expectedVersion,
        String? actor)
    {
        String cleanProjectId = RequireNonEmpty(projectId, "projectId");
        String actorName = NormalizeActor(actor);

        return _store.ExecuteWrite(state =>
        {
            ProjectRecord project = FindProject(state, cleanProjectId);
            List<EventRecord> pendingUpdates = CollectPendingUpdates(state, project.Id, actor);
            DateTimeOffset nowUtc = DateTimeOffset.UtcNow;

            PromptRecord? existing = String.IsNullOrWhiteSpace(promptId)
                ? null
                : project.Prompts.FirstOrDefault(p => String.Equals(p.Id, promptId.Trim(), StringComparison.OrdinalIgnoreCase));

            String eventType;
            String summary;

            if (existing is null)
            {
                String promptTitle = RequireNonEmpty(title ?? String.Empty, "title");
                String promptContent = RequireNonEmpty(content ?? String.Empty, "content");
                String resolvedId = String.IsNullOrWhiteSpace(promptId)
                    ? GenerateUniqueSlug(promptTitle, candidate => project.Prompts.Any(p => String.Equals(p.Id, candidate, StringComparison.OrdinalIgnoreCase)))
                    : NormalizeSlug(promptId, "promptId");

                existing = new PromptRecord
                {
                    Id = resolvedId,
                    Title = promptTitle,
                    Role = String.IsNullOrWhiteSpace(role) ? "instruction" : role.Trim(),
                    TargetModel = String.IsNullOrWhiteSpace(targetModel) ? "any" : targetModel.Trim(),
                    Content = promptContent,
                    Tags = CleanStringList(tags),
                    Version = 1,
                    CreatedAtUtc = nowUtc,
                    UpdatedAtUtc = nowUtc,
                    UpdatedBy = actorName
                };

                project.Prompts.Add(existing);
                eventType = "prompt_created";
                summary = $"Created prompt '{existing.Title}' ({existing.Id}) for target model '{existing.TargetModel}'.";
            }
            else
            {
                if (expectedVersion.HasValue && existing.Version != expectedVersion.Value)
                {
                    throw new StoreException(
                        "version_conflict",
                        $"Prompt '{existing.Id}' is at version {existing.Version}, expected {expectedVersion.Value}.",
                        currentVersion: existing.Version,
                        currentRevision: state.Revision,
                        recentEvents: GetRecentProjectEvents(state, project.Id, 10));
                }

                if (title is not null)
                {
                    existing.Title = RequireNonEmpty(title, "title");
                }

                if (role is not null)
                {
                    existing.Role = String.IsNullOrWhiteSpace(role) ? "instruction" : role.Trim();
                }

                if (targetModel is not null)
                {
                    existing.TargetModel = String.IsNullOrWhiteSpace(targetModel) ? "any" : targetModel.Trim();
                }

                if (content is not null)
                {
                    existing.Content = RequireNonEmpty(content, "content");
                }

                if (tags is not null)
                {
                    existing.Tags = CleanStringList(tags);
                }

                existing.Version++;
                existing.UpdatedAtUtc = nowUtc;
                existing.UpdatedBy = actorName;
                eventType = "prompt_updated";
                summary = $"Updated prompt '{existing.Title}' ({existing.Id}) to version {existing.Version}.";
            }

            project.Version++;
            project.UpdatedAtUtc = nowUtc;
            project.UpdatedBy = actorName;

            RecordEvent(state, project.Id, null, actorName, eventType, summary);
            AdvanceCursorIfNamed(state, project.Id, actor);

            return new PromptPayload
            {
                Revision = state.Revision,
                ProjectId = project.Id,
                ProjectVersion = project.Version,
                Prompt = existing,
                PendingUpdates = pendingUpdates
            };
        });
    }

    public DeletePayload DeletePrompt(String projectId, String promptId, String? actor)
    {
        String cleanProjectId = RequireNonEmpty(projectId, "projectId");
        String cleanPromptId = RequireNonEmpty(promptId, "promptId");
        String actorName = NormalizeActor(actor);

        return _store.ExecuteWrite(state =>
        {
            ProjectRecord project = FindProject(state, cleanProjectId);
            List<EventRecord> pendingUpdates = CollectPendingUpdates(state, project.Id, actor);

            PromptRecord? prompt = project.Prompts.FirstOrDefault(
                p => String.Equals(p.Id, cleanPromptId, StringComparison.OrdinalIgnoreCase));

            if (prompt is null)
            {
                throw new StoreException("prompt_not_found", $"Prompt '{cleanPromptId}' was not found in project '{project.Id}'.");
            }

            project.Prompts.Remove(prompt);
            project.Version++;
            project.UpdatedAtUtc = DateTimeOffset.UtcNow;
            project.UpdatedBy = actorName;

            RecordEvent(state, project.Id, null, actorName, "prompt_deleted", $"Deleted prompt '{prompt.Title}' ({prompt.Id}).");
            AdvanceCursorIfNamed(state, project.Id, actor);

            return new DeletePayload
            {
                Revision = state.Revision,
                Deleted = true,
                Id = prompt.Id,
                PendingUpdates = pendingUpdates
            };
        });
    }

    public NotePayload AddNote(
        String projectId,
        String? assignmentId,
        String? kind,
        String content,
        String? actor)
    {
        String cleanProjectId = RequireNonEmpty(projectId, "projectId");
        String cleanContent = RequireNonEmpty(content, "content");
        String validatedKind = ValidateEnum(kind ?? "progress", ValidNoteKinds, "kind");
        String actorName = NormalizeActor(actor);

        return _store.ExecuteWrite(state =>
        {
            ProjectRecord project = FindProject(state, cleanProjectId);
            List<EventRecord> pendingUpdates = CollectPendingUpdates(state, project.Id, actor);
            DateTimeOffset nowUtc = DateTimeOffset.UtcNow;

            NoteRecord note = new()
            {
                Id = $"note-{Guid.NewGuid():N}"[..13],
                Kind = validatedKind,
                Author = actorName,
                Content = cleanContent,
                CreatedAtUtc = nowUtc
            };

            String? resolvedAssignmentId = null;
            if (!String.IsNullOrWhiteSpace(assignmentId))
            {
                AssignmentRecord assignment = FindAssignment(project, assignmentId);
                assignment.Notes.Add(note);
                assignment.Version++;
                assignment.UpdatedAtUtc = nowUtc;
                assignment.UpdatedBy = actorName;
                resolvedAssignmentId = assignment.Id;
            }
            else
            {
                project.Notes.Add(note);
            }

            project.Version++;
            project.UpdatedAtUtc = nowUtc;
            project.UpdatedBy = actorName;

            String targetLabel = resolvedAssignmentId is null
                ? $"project '{project.Id}'"
                : $"assignment '{resolvedAssignmentId}'";

            RecordEvent(state, project.Id, resolvedAssignmentId, actorName, "note_added", $"Added {validatedKind} note on {targetLabel}.");
            AdvanceCursorIfNamed(state, project.Id, actor);

            return new NotePayload
            {
                Revision = state.Revision,
                ProjectId = project.Id,
                AssignmentId = resolvedAssignmentId,
                Note = note,
                PendingUpdates = pendingUpdates
            };
        });
    }

    public UpdatesPayload PullUpdates(
        String? projectId,
        String? agentId,
        Int64? sinceRevision,
        Int32 limit,
        Boolean advanceCursor)
    {
        Int32 boundedLimit = Math.Clamp(limit <= 0 ? 50 : limit, 1, 500);
        String? cleanProjectId = String.IsNullOrWhiteSpace(projectId) ? null : projectId.Trim();
        String? cleanAgentId = String.IsNullOrWhiteSpace(agentId) ? null : agentId.Trim();

        if (advanceCursor && cleanAgentId is not null)
        {
            return _store.ExecuteWrite(state => PullUpdatesCore(state, cleanProjectId, cleanAgentId, sinceRevision, boundedLimit, true));
        }

        return _store.ExecuteRead(state => PullUpdatesCore(state, cleanProjectId, cleanAgentId, sinceRevision, boundedLimit, false));
    }

    public List<PromptRecord> GetProjectPrompts(String projectId)
    {
        String cleanProjectId = RequireNonEmpty(projectId, "projectId");
        return _store.ExecuteRead(state => FindProject(state, cleanProjectId).Prompts);
    }

    public List<EventRecord> GetProjectEvents(String projectId, Int32 limit)
    {
        String cleanProjectId = RequireNonEmpty(projectId, "projectId");
        Int32 boundedLimit = Math.Clamp(limit <= 0 ? 100 : limit, 1, 500);
        return _store.ExecuteRead(state =>
        {
            ProjectRecord project = FindProject(state, cleanProjectId);
            return GetRecentProjectEvents(state, project.Id, boundedLimit);
        });
    }

    public String BuildProjectBriefingPrompt(String projectId, String? agentId)
    {
        ProjectDetailPayload detail = GetProject(projectId, agentId, 15, false);
        ProjectRecord project = detail.Project;
        StringBuilder builder = new();

        builder.AppendLine($"# Project Briefing: {project.Name} (`{project.Id}`)");
        builder.AppendLine();
        builder.AppendLine($"- Status: {project.Status}");
        builder.AppendLine($"- Version: {project.Version} (Workspace Revision: {detail.Revision})");
        builder.AppendLine($"- Progression: {detail.Progress.CompletionPercent.ToString("0.0", CultureInfo.InvariantCulture)}% ({detail.Progress.CompletedAssignments}/{detail.Progress.TotalAssignments} assignments, {detail.Progress.CompletedSteps}/{detail.Progress.TotalSteps} steps)");
        builder.AppendLine($"- Concurrency Semaphore: {project.ActiveSlots.Count}/{project.MaxConcurrentAgents} active slots");

        if (!String.IsNullOrWhiteSpace(project.Goal))
        {
            builder.AppendLine($"- Goal: {project.Goal}");
        }

        if (!String.IsNullOrWhiteSpace(project.RepositoryPath))
        {
            builder.AppendLine($"- Repository: {project.RepositoryPath}");
        }

        if (!String.IsNullOrWhiteSpace(project.Description))
        {
            builder.AppendLine();
            builder.AppendLine("## Description");
            builder.AppendLine(project.Description);
        }

        if (project.Constraints.Count > 0)
        {
            builder.AppendLine();
            builder.AppendLine("## Constraints");
            foreach (String constraint in project.Constraints)
            {
                builder.AppendLine($"- {constraint}");
            }
        }

        if (project.SharedState.Count > 0)
        {
            builder.AppendLine();
            builder.AppendLine("## Shared State");
            foreach (KeyValuePair<String, String> entry in project.SharedState)
            {
                builder.AppendLine($"- `{entry.Key}`: {entry.Value}");
            }
        }

        if (project.Prompts.Count > 0)
        {
            builder.AppendLine();
            builder.AppendLine("## Stored Prompts");
            foreach (PromptRecord prompt in project.Prompts)
            {
                builder.AppendLine($"### {prompt.Title} (`{prompt.Id}`, role: {prompt.Role}, target: {prompt.TargetModel})");
                builder.AppendLine(prompt.Content);
                builder.AppendLine();
            }
        }

        if (project.Assignments.Count > 0)
        {
            builder.AppendLine("## Assignments");
            foreach (AssignmentRecord assignment in project.Assignments)
            {
                Double pct = ComputeAssignmentCompletion(assignment);
                String leaseText = assignment.Lease is null
                    ? "unclaimed"
                    : $"leased by {assignment.Lease.HolderAgentId} ({assignment.Lease.HolderModel}) until {assignment.Lease.ExpiresAtUtc:O}";
                builder.AppendLine($"- `{assignment.Id}` [{assignment.Status}] ({assignment.Priority}, {pct.ToString("0.0", CultureInfo.InvariantCulture)}%, {leaseText}): {assignment.Title}");
                foreach (StepRecord step in assignment.Steps)
                {
                    builder.AppendLine($"  - [{step.Status}] `{step.Id}` {step.Title}");
                }
            }
        }

        if (detail.PendingUpdates.Count > 0)
        {
            builder.AppendLine();
            builder.AppendLine("## Unseen Updates");
            foreach (EventRecord ev in detail.PendingUpdates)
            {
                builder.AppendLine($"- r{ev.Revision} ({ev.Actor}): {ev.Summary}");
            }
        }

        builder.AppendLine();
        builder.AppendLine("Before editing code or assignment state, acquire a semaphore slot or claim an assignment using your unique agentId, pass expectedVersion on updates, and leave a handoff note when releasing.");
        return builder.ToString();
    }

    public String BuildAssignmentHandoffPrompt(String projectId, String assignmentId)
    {
        String cleanProjectId = RequireNonEmpty(projectId, "projectId");
        String cleanAssignmentId = RequireNonEmpty(assignmentId, "assignmentId");

        return _store.ExecuteRead(state =>
        {
            ProjectRecord project = FindProject(state, cleanProjectId);
            AssignmentRecord assignment = FindAssignment(project, cleanAssignmentId);
            StringBuilder builder = new();

            builder.AppendLine($"# Assignment Handoff: {assignment.Title} (`{assignment.Id}`)");
            builder.AppendLine();
            builder.AppendLine($"- Project: {project.Name} (`{project.Id}`)");
            builder.AppendLine($"- Status: {assignment.Status} | Priority: {assignment.Priority} | Preferred Model: {assignment.PreferredModel}");
            builder.AppendLine($"- Version: {assignment.Version} | Completion: {ComputeAssignmentCompletion(assignment).ToString("0.0", CultureInfo.InvariantCulture)}%");

            if (assignment.DependsOn.Count > 0)
            {
                builder.AppendLine($"- Depends On: {String.Join(", ", assignment.DependsOn)}");
            }

            if (!String.IsNullOrWhiteSpace(assignment.Description))
            {
                builder.AppendLine();
                builder.AppendLine("## Description");
                builder.AppendLine(assignment.Description);
            }

            if (assignment.Steps.Count > 0)
            {
                builder.AppendLine();
                builder.AppendLine("## Steps");
                foreach (StepRecord step in assignment.Steps)
                {
                    String detailSuffix = String.IsNullOrWhiteSpace(step.Details) ? String.Empty : $" — {step.Details}";
                    builder.AppendLine($"- [{step.Status}] `{step.Id}` {step.Title}{detailSuffix}");
                }
            }

            if (assignment.Notes.Count > 0)
            {
                builder.AppendLine();
                builder.AppendLine("## Notes & Handoffs");
                foreach (NoteRecord note in assignment.Notes)
                {
                    builder.AppendLine($"- [{note.Kind}] {note.Author} ({note.CreatedAtUtc:O}): {note.Content}");
                }
            }

            return builder.ToString();
        });
    }

    private static UpdatesPayload PullUpdatesCore(
        WorkspaceState state,
        String? projectId,
        String? agentId,
        Int64? sinceRevision,
        Int32 limit,
        Boolean advanceCursor)
    {
        if (projectId is not null)
        {
            FindProject(state, projectId);
        }

        String cursorKey = BuildCursorKey(projectId ?? "*", agentId ?? String.Empty);
        Int64 fromRevision = sinceRevision ?? (agentId is not null && state.AgentCursors.TryGetValue(cursorKey, out Int64 storedRevision) ? storedRevision : 0);

        List<EventRecord> matching = [];
        foreach (EventRecord ev in state.Events)
        {
            if (ev.Revision <= fromRevision)
            {
                continue;
            }

            if (projectId is not null && !String.Equals(ev.ProjectId, projectId, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (agentId is not null && String.Equals(ev.Actor, agentId, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            matching.Add(ev);
        }

        if (matching.Count > limit)
        {
            matching = matching.GetRange(matching.Count - limit, limit);
        }

        if (advanceCursor && agentId is not null)
        {
            state.AgentCursors[cursorKey] = state.Revision;
        }

        return new UpdatesPayload
        {
            Revision = state.Revision,
            FromRevision = fromRevision,
            ProjectId = projectId,
            AgentId = agentId,
            Events = matching
        };
    }

    private static void EnsureLeaseOwnerOrFree(
        WorkspaceState state,
        ProjectRecord project,
        AssignmentRecord assignment,
        String? agentId)
    {
        if (assignment.Lease is null)
        {
            return;
        }

        if (!String.IsNullOrWhiteSpace(agentId)
            && String.Equals(assignment.Lease.HolderAgentId, agentId.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        throw new StoreException(
            "assignment_locked",
            $"Assignment '{assignment.Id}' is leased by '{assignment.Lease.HolderAgentId}' until {assignment.Lease.ExpiresAtUtc:O}. Claim it or pass matching agentId.",
            currentVersion: assignment.Version,
            currentRevision: state.Revision,
            holderAgentId: assignment.Lease.HolderAgentId,
            expiresAtUtc: assignment.Lease.ExpiresAtUtc,
            recentEvents: GetRecentProjectEvents(state, project.Id, 10));
    }

    private static ProjectSummary BuildProjectSummary(ProjectRecord project)
    {
        return new ProjectSummary
        {
            Id = project.Id,
            Name = project.Name,
            Description = project.Description,
            Status = project.Status,
            MaxConcurrentAgents = project.MaxConcurrentAgents,
            ActiveAgents = project.ActiveSlots.Count,
            PromptCount = project.Prompts.Count,
            Progress = ComputeProjectProgress(project),
            Version = project.Version,
            UpdatedAtUtc = project.UpdatedAtUtc,
            UpdatedBy = project.UpdatedBy
        };
    }

    private static ProjectDetailPayload BuildProjectDetail(
        WorkspaceState state,
        ProjectRecord project,
        Int32 recentEventLimit,
        List<EventRecord> pendingUpdates)
    {
        return new ProjectDetailPayload
        {
            Revision = state.Revision,
            Project = project,
            Progress = ComputeProjectProgress(project),
            RecentEvents = GetRecentProjectEvents(state, project.Id, recentEventLimit),
            PendingUpdates = pendingUpdates
        };
    }

    private static AssignmentPayload BuildAssignmentPayload(
        WorkspaceState state,
        ProjectRecord project,
        AssignmentRecord assignment,
        List<EventRecord> pendingUpdates)
    {
        return new AssignmentPayload
        {
            Revision = state.Revision,
            ProjectId = project.Id,
            ProjectVersion = project.Version,
            Assignment = assignment,
            AssignmentCompletionPercent = ComputeAssignmentCompletion(assignment),
            ProjectProgress = ComputeProjectProgress(project),
            PendingUpdates = pendingUpdates
        };
    }

    private static SemaphoreStatusPayload BuildSemaphoreStatus(
        WorkspaceState state,
        ProjectRecord project,
        List<EventRecord> pendingUpdates)
    {
        List<AssignmentLeaseSummary> leases = [];
        foreach (AssignmentRecord assignment in project.Assignments)
        {
            if (assignment.Lease is not null)
            {
                leases.Add(new AssignmentLeaseSummary
                {
                    AssignmentId = assignment.Id,
                    Title = assignment.Title,
                    HolderAgentId = assignment.Lease.HolderAgentId,
                    HolderModel = assignment.Lease.HolderModel,
                    ExpiresAtUtc = assignment.Lease.ExpiresAtUtc
                });
            }
        }

        return new SemaphoreStatusPayload
        {
            Revision = state.Revision,
            ProjectId = project.Id,
            MaxConcurrentAgents = project.MaxConcurrentAgents,
            ActiveCount = project.ActiveSlots.Count,
            AvailablePermits = Math.Max(0, project.MaxConcurrentAgents - project.ActiveSlots.Count),
            ActiveSlots = project.ActiveSlots,
            LeasedAssignments = leases,
            PendingUpdates = pendingUpdates
        };
    }

    private static ProgressSummary ComputeProjectProgress(ProjectRecord project)
    {
        Int32 totalAssignments = 0;
        Int32 completedAssignments = 0;
        Int32 activeAssignments = 0;
        Int32 blockedAssignments = 0;
        Int32 totalSteps = 0;
        Int32 completedSteps = 0;
        Double assignmentScoreSum = 0.0;

        foreach (AssignmentRecord assignment in project.Assignments)
        {
            if (String.Equals(assignment.Status, "cancelled", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            totalAssignments++;
            if (String.Equals(assignment.Status, "completed", StringComparison.OrdinalIgnoreCase))
            {
                completedAssignments++;
            }
            else if (String.Equals(assignment.Status, "in_progress", StringComparison.OrdinalIgnoreCase)
                || String.Equals(assignment.Status, "in_review", StringComparison.OrdinalIgnoreCase))
            {
                activeAssignments++;
            }
            else if (String.Equals(assignment.Status, "blocked", StringComparison.OrdinalIgnoreCase))
            {
                blockedAssignments++;
            }

            foreach (StepRecord step in assignment.Steps)
            {
                totalSteps++;
                if (String.Equals(step.Status, "completed", StringComparison.OrdinalIgnoreCase)
                    || String.Equals(step.Status, "skipped", StringComparison.OrdinalIgnoreCase))
                {
                    completedSteps++;
                }
            }

            assignmentScoreSum += ComputeAssignmentCompletion(assignment);
        }

        Double completionPercent = totalAssignments == 0
            ? 0.0
            : Math.Round(assignmentScoreSum / totalAssignments, 1);

        return new ProgressSummary
        {
            TotalAssignments = totalAssignments,
            CompletedAssignments = completedAssignments,
            ActiveAssignments = activeAssignments,
            BlockedAssignments = blockedAssignments,
            TotalSteps = totalSteps,
            CompletedSteps = completedSteps,
            CompletionPercent = completionPercent
        };
    }

    private static Double ComputeAssignmentCompletion(AssignmentRecord assignment)
    {
        if (String.Equals(assignment.Status, "completed", StringComparison.OrdinalIgnoreCase))
        {
            return 100.0;
        }

        if (assignment.Steps.Count == 0)
        {
            return 0.0;
        }

        Int32 doneCount = 0;
        foreach (StepRecord step in assignment.Steps)
        {
            if (String.Equals(step.Status, "completed", StringComparison.OrdinalIgnoreCase)
                || String.Equals(step.Status, "skipped", StringComparison.OrdinalIgnoreCase))
            {
                doneCount++;
            }
        }

        return Math.Round((Double)doneCount * 100.0 / assignment.Steps.Count, 1);
    }

    private static List<EventRecord> CollectPendingUpdates(WorkspaceState state, String projectId, String? agentId)
    {
        if (String.IsNullOrWhiteSpace(agentId))
        {
            return [];
        }

        String cleanAgentId = agentId.Trim();
        String cursorKey = BuildCursorKey(projectId, cleanAgentId);
        if (!state.AgentCursors.TryGetValue(cursorKey, out Int64 lastSeenRevision))
        {
            return [];
        }

        List<EventRecord> updates = [];
        foreach (EventRecord ev in state.Events)
        {
            if (ev.Revision > lastSeenRevision
                && String.Equals(ev.ProjectId, projectId, StringComparison.OrdinalIgnoreCase)
                && !String.Equals(ev.Actor, cleanAgentId, StringComparison.OrdinalIgnoreCase))
            {
                updates.Add(ev);
            }
        }

        return updates;
    }

    private static void AdvanceCursorIfNamed(WorkspaceState state, String projectId, String? agentId)
    {
        if (String.IsNullOrWhiteSpace(agentId))
        {
            return;
        }

        String cursorKey = BuildCursorKey(projectId, agentId.Trim());
        state.AgentCursors[cursorKey] = state.Revision;
    }

    private static String BuildCursorKey(String projectId, String agentId)
    {
        return $"{projectId.Trim().ToLowerInvariant()}:{agentId.Trim().ToLowerInvariant()}";
    }

    private static List<EventRecord> GetRecentProjectEvents(WorkspaceState state, String projectId, Int32 limit)
    {
        List<EventRecord> result = [];
        for (Int32 index = state.Events.Count - 1; index >= 0 && result.Count < limit; index--)
        {
            EventRecord ev = state.Events[index];
            if (String.Equals(ev.ProjectId, projectId, StringComparison.OrdinalIgnoreCase))
            {
                result.Add(ev);
            }
        }

        result.Reverse();
        return result;
    }

    private static void RecordEvent(
        WorkspaceState state,
        String projectId,
        String? assignmentId,
        String actor,
        String eventType,
        String summary)
    {
        state.Revision++;
        state.Events.Add(new EventRecord
        {
            Revision = state.Revision,
            TimestampUtc = DateTimeOffset.UtcNow,
            ProjectId = projectId,
            AssignmentId = assignmentId,
            Actor = actor,
            EventType = eventType,
            Summary = summary
        });
    }

    private static ProjectRecord FindProject(WorkspaceState state, String projectId)
    {
        ProjectRecord? project = state.Projects.FirstOrDefault(
            p => String.Equals(p.Id, projectId.Trim(), StringComparison.OrdinalIgnoreCase));

        if (project is null)
        {
            throw new StoreException("project_not_found", $"Project '{projectId}' was not found.");
        }

        return project;
    }

    private static AssignmentRecord FindAssignment(ProjectRecord project, String assignmentId)
    {
        AssignmentRecord? assignment = project.Assignments.FirstOrDefault(
            a => String.Equals(a.Id, assignmentId.Trim(), StringComparison.OrdinalIgnoreCase));

        if (assignment is null)
        {
            throw new StoreException("assignment_not_found", $"Assignment '{assignmentId}' was not found in project '{project.Id}'.");
        }

        return assignment;
    }

    private static String FormatSlotEvent(String verb, SemaphoreSlotRecord slot)
    {
        String scopesText = slot.LockedScopes.Count == 0
            ? "no exclusive scopes"
            : $"scopes [{String.Join(", ", slot.LockedScopes)}]";
        return $"{verb} semaphore slot for '{slot.AgentId}' ({slot.Model}) with {scopesText} until {slot.ExpiresAtUtc:O}.";
    }

    private static String? FindOverlappingScope(List<String> existingScopes, List<String> requestedScopes)
    {
        foreach (String requested in requestedScopes)
        {
            foreach (String existing in existingScopes)
            {
                if (ScopesOverlap(existing, requested))
                {
                    return requested;
                }
            }
        }

        return null;
    }

    private static Boolean ScopesOverlap(String left, String right)
    {
        if (String.Equals(left, "*", StringComparison.Ordinal) || String.Equals(right, "*", StringComparison.Ordinal))
        {
            return true;
        }

        if (String.Equals(left, right, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (left.StartsWith($"{right}/", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (right.StartsWith($"{left}/", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }

    private static List<String> NormalizeScopes(List<String>? scopes)
    {
        List<String> normalized = [];
        if (scopes is null)
        {
            return normalized;
        }

        foreach (String rawScope in scopes)
        {
            if (String.IsNullOrWhiteSpace(rawScope))
            {
                continue;
            }

            String clean = rawScope.Trim().Replace('\\', '/').Trim('/');
            if (String.IsNullOrEmpty(clean))
            {
                clean = "*";
            }

            if (!normalized.Contains(clean, StringComparer.OrdinalIgnoreCase))
            {
                normalized.Add(clean);
            }
        }

        return normalized;
    }

    private static List<String> CleanStringList(List<String>? values)
    {
        List<String> result = [];
        if (values is null)
        {
            return result;
        }

        foreach (String value in values)
        {
            if (!String.IsNullOrWhiteSpace(value))
            {
                String trimmed = value.Trim();
                if (!result.Contains(trimmed, StringComparer.Ordinal))
                {
                    result.Add(trimmed);
                }
            }
        }

        return result;
    }

    private static Dictionary<String, String> CleanStringMap(Dictionary<String, String>? values)
    {
        Dictionary<String, String> result = new(StringComparer.Ordinal);
        if (values is null)
        {
            return result;
        }

        foreach (KeyValuePair<String, String> entry in values)
        {
            if (!String.IsNullOrWhiteSpace(entry.Key))
            {
                result[entry.Key.Trim()] = entry.Value ?? String.Empty;
            }
        }

        return result;
    }

    private static String RequireNonEmpty(String value, String fieldName)
    {
        if (String.IsNullOrWhiteSpace(value))
        {
            throw new StoreException("invalid_argument", $"Field '{fieldName}' is required.");
        }

        return value.Trim();
    }

    private static String NormalizeActor(String? actor)
    {
        return String.IsNullOrWhiteSpace(actor) ? "anonymous" : actor.Trim();
    }

    private static Int32 ValidateCapacity(Int32 value)
    {
        if (value < MinConcurrentAgents || value > MaxConcurrentAgents)
        {
            throw new StoreException("invalid_argument", $"maxConcurrentAgents must be between {MinConcurrentAgents} and {MaxConcurrentAgents}.");
        }

        return value;
    }

    private static Int32 ValidateLeaseMinutes(Int32? leaseMinutes)
    {
        Int32 resolved = leaseMinutes ?? DefaultLeaseMinutes;
        if (resolved < MinLeaseMinutes || resolved > MaxLeaseMinutes)
        {
            throw new StoreException("invalid_argument", $"leaseMinutes must be between {MinLeaseMinutes} and {MaxLeaseMinutes}.");
        }

        return resolved;
    }

    private static String ValidateEnum(String value, HashSet<String> allowed, String fieldName)
    {
        String trimmed = value.Trim().ToLowerInvariant();
        if (!allowed.Contains(trimmed))
        {
            throw new StoreException("invalid_argument", $"Invalid {fieldName} '{value}'. Allowed values: {String.Join(", ", allowed)}.");
        }

        return trimmed;
    }

    private static String NormalizeSlug(String value, String fieldName)
    {
        String slug = Slugify(value);
        if (String.IsNullOrEmpty(slug))
        {
            throw new StoreException("invalid_argument", $"Field '{fieldName}' must contain alphanumeric characters.");
        }

        return slug;
    }

    private static String GenerateUniqueSlug(String source, Func<String, Boolean> exists)
    {
        String baseSlug = Slugify(source);
        if (String.IsNullOrEmpty(baseSlug))
        {
            baseSlug = "item";
        }

        if (!exists(baseSlug))
        {
            return baseSlug;
        }

        Int32 suffix = 2;
        while (true)
        {
            String candidate = $"{baseSlug}-{suffix}";
            if (!exists(candidate))
            {
                return candidate;
            }

            suffix++;
        }
    }

    private static String Slugify(String value)
    {
        StringBuilder builder = new();
        Boolean lastDash = false;

        foreach (Char ch in value.Trim().ToLowerInvariant())
        {
            if (Char.IsAsciiLetterOrDigit(ch))
            {
                builder.Append(ch);
                lastDash = false;
            }
            else if ((ch == '-' || ch == '_' || ch == ' ' || ch == '.' || ch == '/') && !lastDash && builder.Length > 0)
            {
                builder.Append('-');
                lastDash = true;
            }
        }

        String result = builder.ToString().Trim('-');
        return result.Length > 64 ? result[..64].Trim('-') : result;
    }
}
