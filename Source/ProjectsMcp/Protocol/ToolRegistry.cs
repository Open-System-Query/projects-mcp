using System.Text.Json;
using ProjectsMcp.Models;

namespace ProjectsMcp.Protocol;

public static class ToolRegistry
{
    public static List<ToolDefinition> CreateDefinitions()
    {
        return
        [
            Define(
                "project_list",
                "List all shared projects with progression percentages, active semaphore counts, and latest workspace revision.",
                """
                {
                  "type": "object",
                  "properties": {
                    "status": {
                      "type": "string",
                      "enum": ["active", "paused", "completed", "archived"],
                      "description": "Optional project status filter."
                    }
                  },
                  "additionalProperties": false
                }
                """),
            Define(
                "project_create",
                "Create a new shared project with goal, constraints, concurrency semaphore limit, and initial shared state.",
                """
                {
                  "type": "object",
                  "required": ["name"],
                  "properties": {
                    "id": { "type": "string", "description": "Optional slug identifier." },
                    "name": { "type": "string", "description": "Project display name." },
                    "description": { "type": "string", "description": "Project overview." },
                    "goal": { "type": "string", "description": "Primary objective for collaborating models." },
                    "repositoryPath": { "type": "string", "description": "Local path or repository URL." },
                    "maxConcurrentAgents": { "type": "integer", "minimum": 1, "maximum": 64, "description": "Semaphore permit limit for simultaneous AI sessions." },
                    "constraints": { "type": "array", "items": { "type": "string" }, "description": "Shared rules every model must follow." },
                    "sharedState": { "type": "object", "additionalProperties": { "type": "string" }, "description": "Initial key-value project state." },
                    "agentId": { "type": "string", "description": "Identifier of the calling AI agent or session." }
                  },
                  "additionalProperties": false
                }
                """),
            Define(
                "project_get",
                "Get the complete state of a project including prompts, assignments, steps, active semaphore slots, progression, and unseen updates.",
                """
                {
                  "type": "object",
                  "required": ["projectId"],
                  "properties": {
                    "projectId": { "type": "string", "description": "Project identifier." },
                    "agentId": { "type": "string", "description": "Calling agent identifier used to compute pendingUpdates." },
                    "recentEventLimit": { "type": "integer", "minimum": 1, "maximum": 200, "description": "Maximum number of recent events to return." },
                    "acknowledgeUpdates": { "type": "boolean", "description": "Advance this agent's update cursor when true (default: true)." }
                  },
                  "additionalProperties": false
                }
                """),
            Define(
                "project_update",
                "Update project metadata, constraints, concurrency limit, or merge/remove sharedState entries with optional optimistic version checking.",
                """
                {
                  "type": "object",
                  "required": ["projectId"],
                  "properties": {
                    "projectId": { "type": "string" },
                    "name": { "type": "string" },
                    "description": { "type": "string" },
                    "goal": { "type": "string" },
                    "repositoryPath": { "type": "string" },
                    "status": { "type": "string", "enum": ["active", "paused", "completed", "archived"] },
                    "maxConcurrentAgents": { "type": "integer", "minimum": 1, "maximum": 64 },
                    "constraints": { "type": "array", "items": { "type": "string" } },
                    "setState": { "type": "object", "additionalProperties": { "type": "string" }, "description": "Key-value entries to add or update in sharedState." },
                    "removeStateKeys": { "type": "array", "items": { "type": "string" }, "description": "Keys to remove from sharedState." },
                    "expectedVersion": { "type": "integer", "description": "Optional optimistic concurrency check against project.version." },
                    "agentId": { "type": "string" }
                  },
                  "additionalProperties": false
                }
                """),
            Define(
                "project_delete",
                "Permanently delete a project and its assignments, prompts, and leases.",
                """
                {
                  "type": "object",
                  "required": ["projectId"],
                  "properties": {
                    "projectId": { "type": "string" },
                    "agentId": { "type": "string" }
                  },
                  "additionalProperties": false
                }
                """),
            Define(
                "semaphore_acquire",
                "Acquire or renew a concurrency semaphore permit on a project and optionally lock file or subsystem scopes so multiple AIs can collaborate safely.",
                """
                {
                  "type": "object",
                  "required": ["projectId", "agentId"],
                  "properties": {
                    "projectId": { "type": "string" },
                    "agentId": { "type": "string", "description": "Unique agent/session identifier (for example claude-1 or gemini-review)." },
                    "model": { "type": "string", "description": "Model name (for example claude, chatgpt, gemini)." },
                    "purpose": { "type": "string", "description": "Short summary of what this agent is doing." },
                    "scopes": { "type": "array", "items": { "type": "string" }, "description": "Optional exclusive file paths or area prefixes to lock." },
                    "leaseMinutes": { "type": "integer", "minimum": 1, "maximum": 1440, "description": "Lease duration before automatic expiration (default: 15)." }
                  },
                  "additionalProperties": false
                }
                """),
            Define(
                "semaphore_renew",
                "Extend the TTL on an agent's active semaphore slot and assignment leases.",
                """
                {
                  "type": "object",
                  "required": ["projectId", "agentId"],
                  "properties": {
                    "projectId": { "type": "string" },
                    "agentId": { "type": "string" },
                    "assignmentId": { "type": "string", "description": "Optional specific assignment lease to renew; omits to renew all leases held by agentId." },
                    "leaseMinutes": { "type": "integer", "minimum": 1, "maximum": 1440 }
                  },
                  "additionalProperties": false
                }
                """),
            Define(
                "semaphore_release",
                "Release an agent's semaphore permit and optionally release its leased assignments.",
                """
                {
                  "type": "object",
                  "required": ["projectId", "agentId"],
                  "properties": {
                    "projectId": { "type": "string" },
                    "agentId": { "type": "string" },
                    "releaseAssignments": { "type": "boolean", "description": "Also release all assignments currently leased by this agent (default: true)." }
                  },
                  "additionalProperties": false
                }
                """),
            Define(
                "semaphore_status",
                "Inspect active semaphore permits, available capacity, locked scopes, and leased assignments on a project.",
                """
                {
                  "type": "object",
                  "required": ["projectId"],
                  "properties": {
                    "projectId": { "type": "string" },
                    "agentId": { "type": "string" }
                  },
                  "additionalProperties": false
                }
                """),
            Define(
                "assignment_create",
                "Create a new assignment inside a project with priority, preferred model, dependencies, and ordered steps.",
                """
                {
                  "type": "object",
                  "required": ["projectId", "title"],
                  "properties": {
                    "projectId": { "type": "string" },
                    "assignmentId": { "type": "string", "description": "Optional slug identifier." },
                    "title": { "type": "string" },
                    "description": { "type": "string" },
                    "priority": { "type": "string", "enum": ["low", "normal", "high", "critical"] },
                    "preferredModel": { "type": "string", "description": "Suggested model such as claude, chatgpt, gemini, or any." },
                    "dependsOn": { "type": "array", "items": { "type": "string" }, "description": "Assignment IDs that must be completed first." },
                    "steps": {
                      "type": "array",
                      "items": {
                        "type": "object",
                        "required": ["title"],
                        "properties": {
                          "id": { "type": "string" },
                          "title": { "type": "string" },
                          "details": { "type": "string" },
                          "status": { "type": "string", "enum": ["pending", "in_progress", "completed", "skipped", "blocked"] },
                          "order": { "type": "integer" }
                        },
                        "additionalProperties": false
                      }
                    },
                    "agentId": { "type": "string" }
                  },
                  "additionalProperties": false
                }
                """),
            Define(
                "assignment_update",
                "Update an assignment's status, description, priority, preferred model, or dependencies (enforces lease ownership and optional expectedVersion).",
                """
                {
                  "type": "object",
                  "required": ["projectId", "assignmentId"],
                  "properties": {
                    "projectId": { "type": "string" },
                    "assignmentId": { "type": "string" },
                    "title": { "type": "string" },
                    "description": { "type": "string" },
                    "status": { "type": "string", "enum": ["pending", "in_progress", "blocked", "in_review", "completed", "cancelled"] },
                    "priority": { "type": "string", "enum": ["low", "normal", "high", "critical"] },
                    "preferredModel": { "type": "string" },
                    "dependsOn": { "type": "array", "items": { "type": "string" } },
                    "expectedVersion": { "type": "integer" },
                    "agentId": { "type": "string" }
                  },
                  "additionalProperties": false
                }
                """),
            Define(
                "assignment_claim",
                "Claim an exclusive lease on an assignment (and acquire a project semaphore slot if needed) so only one model edits it at a time.",
                """
                {
                  "type": "object",
                  "required": ["projectId", "assignmentId", "agentId"],
                  "properties": {
                    "projectId": { "type": "string" },
                    "assignmentId": { "type": "string" },
                    "agentId": { "type": "string" },
                    "model": { "type": "string" },
                    "leaseMinutes": { "type": "integer", "minimum": 1, "maximum": 1440 },
                    "force": { "type": "boolean", "description": "Forcefully take over an existing lease." },
                    "ignoreDependencies": { "type": "boolean", "description": "Allow claiming even when dependsOn assignments are not completed." }
                  },
                  "additionalProperties": false
                }
                """),
            Define(
                "assignment_release",
                "Release an exclusive lease on an assignment, optionally transitioning status and recording a handoff note for the next AI model.",
                """
                {
                  "type": "object",
                  "required": ["projectId", "assignmentId", "agentId"],
                  "properties": {
                    "projectId": { "type": "string" },
                    "assignmentId": { "type": "string" },
                    "agentId": { "type": "string" },
                    "nextStatus": { "type": "string", "enum": ["pending", "in_progress", "blocked", "in_review", "completed", "cancelled"] },
                    "handoffNote": { "type": "string", "description": "Summary of progress, touched files, and next actions for another model." },
                    "force": { "type": "boolean" }
                  },
                  "additionalProperties": false
                }
                """),
            Define(
                "step_upsert",
                "Add a new progression step or update an existing step inside an assignment and recompute completion percentage.",
                """
                {
                  "type": "object",
                  "required": ["projectId", "assignmentId"],
                  "properties": {
                    "projectId": { "type": "string" },
                    "assignmentId": { "type": "string" },
                    "stepId": { "type": "string", "description": "Existing step ID to update, or custom ID when adding." },
                    "title": { "type": "string" },
                    "details": { "type": "string" },
                    "status": { "type": "string", "enum": ["pending", "in_progress", "completed", "skipped", "blocked"] },
                    "order": { "type": "integer" },
                    "agentId": { "type": "string" }
                  },
                  "additionalProperties": false
                }
                """),
            Define(
                "prompt_upsert",
                "Create or update a reusable shared prompt or instruction block stored inside a project.",
                """
                {
                  "type": "object",
                  "required": ["projectId"],
                  "properties": {
                    "projectId": { "type": "string" },
                    "promptId": { "type": "string" },
                    "title": { "type": "string" },
                    "role": { "type": "string", "description": "Category such as system, instruction, review, architecture, or task." },
                    "targetModel": { "type": "string", "description": "Intended model such as any, claude, chatgpt, or gemini." },
                    "content": { "type": "string" },
                    "tags": { "type": "array", "items": { "type": "string" } },
                    "expectedVersion": { "type": "integer" },
                    "agentId": { "type": "string" }
                  },
                  "additionalProperties": false
                }
                """),
            Define(
                "prompt_delete",
                "Delete a stored prompt from a project.",
                """
                {
                  "type": "object",
                  "required": ["projectId", "promptId"],
                  "properties": {
                    "projectId": { "type": "string" },
                    "promptId": { "type": "string" },
                    "agentId": { "type": "string" }
                  },
                  "additionalProperties": false
                }
                """),
            Define(
                "note_add",
                "Append a timestamped handoff, decision, progress update, blocker, or review note to a project or assignment.",
                """
                {
                  "type": "object",
                  "required": ["projectId", "content"],
                  "properties": {
                    "projectId": { "type": "string" },
                    "assignmentId": { "type": "string" },
                    "kind": { "type": "string", "enum": ["handoff", "decision", "progress", "blocker", "review"] },
                    "content": { "type": "string" },
                    "agentId": { "type": "string" }
                  },
                  "additionalProperties": false
                }
                """),
            Define(
                "updates_pull",
                "Pull all workspace or project updates recorded since a given revision or since this agent's last synchronized cursor.",
                """
                {
                  "type": "object",
                  "properties": {
                    "projectId": { "type": "string" },
                    "agentId": { "type": "string" },
                    "sinceRevision": { "type": "integer", "minimum": 0 },
                    "limit": { "type": "integer", "minimum": 1, "maximum": 500 },
                    "advanceCursor": { "type": "boolean", "description": "Advance this agent's stored revision cursor (default: true)." }
                  },
                  "additionalProperties": false
                }
                """)
        ];
    }

    private static ToolDefinition Define(String name, String description, String schemaJson)
    {
        using JsonDocument document = JsonDocument.Parse(schemaJson);
        return new ToolDefinition
        {
            Name = name,
            Description = description,
            InputSchema = document.RootElement.Clone()
        };
    }
}
