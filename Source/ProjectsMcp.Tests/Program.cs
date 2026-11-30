using System.Text.Json;
using ProjectsMcp.Models;
using ProjectsMcp.Protocol;
using ProjectsMcp.Serialization;
using ProjectsMcp.Services;
using ProjectsMcp.Storage;

namespace ProjectsMcp.Tests;

public static class Program
{
    public static Int32 Main()
    {
        List<(String Name, Action Test)> tests =
        [
            ("Project lifecycle and optimistic concurrency", TestProjectLifecycleAndOptimisticConcurrency),
            ("Semaphore capacity and scope locks", TestSemaphoreCapacityAndScopeLocks),
            ("Assignment leases dependencies and progression", TestAssignmentLeasesDependenciesAndProgression),
            ("Prompts notes and cross-agent pending updates", TestPromptsNotesAndCrossAgentUpdates),
            ("Automatic lease expiration pruning", TestExpiredLeasePruning),
            ("MCP JSON-RPC protocol tools resources and prompts", TestMcpJsonRpcProtocol),
            ("Concurrent multi-agent writes without data loss", TestConcurrentWrites)
        ];

        Int32 passed = 0;
        foreach ((String name, Action test) in tests)
        {
            try
            {
                test();
                Console.WriteLine($"PASS: {name}");
                passed++;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"FAIL: {name} -> {ex.Message}");
                return 1;
            }
        }

        Console.WriteLine($"All {passed}/{tests.Count} tests passed.");
        return 0;
    }

    private static void TestProjectLifecycleAndOptimisticConcurrency()
    {
        String tempPath = CreateTempStatePath();
        try
        {
            ProjectStore store = new(tempPath);
            ProjectCoordinator coordinator = new(store);

            ProjectDetailPayload created = coordinator.CreateProject(
                null,
                "Core API",
                "Backend service",
                "Ship v1",
                "C:/repo/core-api",
                2,
                ["No var", "Native AOT"],
                new Dictionary<String, String> { ["branch"] = "main" },
                "claude-1");

            AssertEqual("core-api", created.Project.Id, "Project slug");
            AssertEqual(1L, created.Project.Version, "Initial version");
            AssertEqual("main", created.Project.SharedState["branch"], "Initial shared state");

            ProjectDetailPayload updated = coordinator.UpdateProject(
                "core-api",
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                new Dictionary<String, String> { ["branch"] = "feat/auth", ["stage"] = "dev" },
                null,
                1L,
                "gemini-1");

            AssertEqual(2L, updated.Project.Version, "Updated version");
            AssertEqual("feat/auth", updated.Project.SharedState["branch"], "Updated branch");

            StoreException conflict = AssertThrows<StoreException>(() =>
                coordinator.UpdateProject(
                    "core-api",
                    null,
                    null,
                    "Stale write",
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    1L,
                    "chatgpt-1"));

            AssertEqual("version_conflict", conflict.Code, "Conflict error code");
            AssertEqual(2L, conflict.CurrentVersion ?? 0L, "Conflict current version");

            DeletePayload deleted = coordinator.DeleteProject("core-api", "claude-1");
            AssertTrue(deleted.Deleted, "Project deleted");
            AssertEqual(0, coordinator.ListProjects(null).Projects.Count, "Empty project list");
        }
        finally
        {
            CleanupTempState(tempPath);
        }
    }

    private static void TestSemaphoreCapacityAndScopeLocks()
    {
        String tempPath = CreateTempStatePath();
        try
        {
            ProjectStore store = new(tempPath);
            ProjectCoordinator coordinator = new(store);

            coordinator.CreateProject("app", "App", null, null, null, 2, null, null, "owner");

            SemaphoreAcquirePayload claudeSlot = coordinator.AcquireSemaphore(
                "app",
                "claude-1",
                "claude",
                "Auth refactor",
                ["src/auth", "src/shared/types.cs"],
                15);
            AssertEqual(1, claudeSlot.AvailablePermits, "One permit remaining");

            StoreException scopeConflict = AssertThrows<StoreException>(() =>
                coordinator.AcquireSemaphore(
                    "app",
                    "gemini-1",
                    "gemini",
                    "Login fix",
                    ["src/auth/login.cs"],
                    15));
            AssertEqual("scope_conflict", scopeConflict.Code, "Overlapping scope conflict");
            AssertEqual("claude-1", scopeConflict.HolderAgentId ?? String.Empty, "Scope holder");

            SemaphoreAcquirePayload geminiSlot = coordinator.AcquireSemaphore(
                "app",
                "gemini-1",
                "gemini",
                "UI polish",
                ["src/ui"],
                15);
            AssertEqual(0, geminiSlot.AvailablePermits, "Zero permits remaining");

            StoreException fullError = AssertThrows<StoreException>(() =>
                coordinator.AcquireSemaphore(
                    "app",
                    "chatgpt-1",
                    "chatgpt",
                    "Docs",
                    ["docs"],
                    15));
            AssertEqual("semaphore_full", fullError.Code, "Semaphore capacity error");

            SemaphoreReleasePayload released = coordinator.ReleaseSemaphore("app", "claude-1", true);
            AssertTrue(released.SlotReleased, "Claude slot released");
            AssertEqual(1, released.AvailablePermits, "One permit free again");

            SemaphoreAcquirePayload chatgptSlot = coordinator.AcquireSemaphore(
                "app",
                "chatgpt-1",
                "chatgpt",
                "Auth docs",
                ["src/auth/readme.md"],
                15);
            AssertEqual(0, chatgptSlot.AvailablePermits, "ChatGPT acquired freed permit");
        }
        finally
        {
            CleanupTempState(tempPath);
        }
    }

    private static void TestAssignmentLeasesDependenciesAndProgression()
    {
        String tempPath = CreateTempStatePath();
        try
        {
            ProjectStore store = new(tempPath);
            ProjectCoordinator coordinator = new(store);

            coordinator.CreateProject("platform", "Platform", null, null, null, 3, null, null, "owner");

            AssignmentPayload schemaTask = coordinator.CreateAssignment(
                "platform",
                "schema",
                "Define schema",
                "Create models",
                "high",
                "claude",
                null,
                [
                    new StepInput { Id = "s1", Title = "Draft models" },
                    new StepInput { Id = "s2", Title = "Add serializer" }
                ],
                "owner");

            coordinator.CreateAssignment(
                "platform",
                "api",
                "Build API",
                "Expose endpoints",
                "normal",
                "gemini",
                ["schema"],
                [
                    new StepInput { Id = "a1", Title = "Add handlers" }
                ],
                "owner");

            StoreException depError = AssertThrows<StoreException>(() =>
                coordinator.ClaimAssignment("platform", "api", "gemini-1", "gemini", 15, false, false));
            AssertEqual("unmet_dependencies", depError.Code, "Unmet dependency blocks claim");

            AssignmentPayload claimed = coordinator.ClaimAssignment("platform", "schema", "claude-1", "claude", 15, false, false);
            AssertEqual("in_progress", claimed.Assignment.Status, "Claim transitions pending to in_progress");
            AssertEqual("claude-1", claimed.Assignment.Lease?.HolderAgentId ?? String.Empty, "Lease holder");

            StoreException lockError = AssertThrows<StoreException>(() =>
                coordinator.UpsertStep("platform", "schema", "s1", null, null, "completed", null, "gemini-1"));
            AssertEqual("assignment_locked", lockError.Code, "Non-holder cannot mutate locked assignment");

            AssignmentPayload afterStep1 = coordinator.UpsertStep("platform", "schema", "s1", null, "Done", "completed", null, "claude-1");
            AssertEqual(50.0, afterStep1.AssignmentCompletionPercent, "Half steps completed");

            AssignmentPayload afterStep2 = coordinator.UpsertStep("platform", "schema", "s2", null, "Done", "completed", null, "claude-1");
            AssertEqual(100.0, afterStep2.AssignmentCompletionPercent, "All steps completed");

            AssignmentPayload released = coordinator.ReleaseAssignment(
                "platform",
                "schema",
                "claude-1",
                "completed",
                "Schema and AOT context complete.",
                false);
            AssertTrue(released.Assignment.Lease is null, "Lease cleared on release");
            AssertEqual(1, released.Assignment.Notes.Count, "Handoff note recorded");
            AssertEqual(50.0, released.ProjectProgress.CompletionPercent, "Project progress 50%");

            AssignmentPayload apiClaimed = coordinator.ClaimAssignment("platform", "api", "gemini-1", "gemini", 15, false, false);
            AssertEqual("gemini-1", apiClaimed.Assignment.Lease?.HolderAgentId ?? String.Empty, "Dependent assignment now claimable");
            AssertEqual("schema", schemaTask.Assignment.Id, "Schema task id");
        }
        finally
        {
            CleanupTempState(tempPath);
        }
    }

    private static void TestPromptsNotesAndCrossAgentUpdates()
    {
        String tempPath = CreateTempStatePath();
        try
        {
            ProjectStore store = new(tempPath);
            ProjectCoordinator coordinator = new(store);

            coordinator.CreateProject("web", "Web", null, "Build site", null, 4, null, null, "claude-1");
            coordinator.GetProject("web", "gemini-1", 20, true);

            PromptPayload prompt = coordinator.UpsertPrompt(
                "web",
                "review-rules",
                "Code Review Prompt",
                "review",
                "gemini",
                "Check edge cases and AOT safety.",
                ["review", "aot"],
                null,
                "claude-1");
            AssertEqual("review-rules", prompt.Prompt.Id, "Prompt id");

            coordinator.AddNote("web", null, "decision", "Use source-generated JSON everywhere.", "claude-1");

            ProjectDetailPayload geminiView = coordinator.GetProject("web", "gemini-1", 20, true);
            AssertEqual(2, geminiView.PendingUpdates.Count, "Gemini sees both updates from Claude");

            ProjectDetailPayload geminiSecondView = coordinator.GetProject("web", "gemini-1", 20, true);
            AssertEqual(0, geminiSecondView.PendingUpdates.Count, "Cursor advanced so no duplicate updates");

            UpdatesPayload chatgptPull = coordinator.PullUpdates("web", "chatgpt-1", 0, 50, true);
            AssertTrue(chatgptPull.Events.Count >= 3, "ChatGPT receives full history from revision 0");

            DeletePayload promptDeleted = coordinator.DeletePrompt("web", "review-rules", "claude-1");
            AssertTrue(promptDeleted.Deleted, "Prompt deleted");
        }
        finally
        {
            CleanupTempState(tempPath);
        }
    }

    private static void TestExpiredLeasePruning()
    {
        WorkspaceState state = new();
        DateTimeOffset past = DateTimeOffset.UtcNow.AddMinutes(-5);
        ProjectRecord project = new()
        {
            Id = "demo",
            Name = "Demo",
            ActiveSlots =
            [
                new SemaphoreSlotRecord
                {
                    Token = "t1",
                    AgentId = "stale-agent",
                    Model = "claude",
                    AcquiredAtUtc = past.AddMinutes(-15),
                    ExpiresAtUtc = past
                }
            ],
            Assignments =
            [
                new AssignmentRecord
                {
                    Id = "task-1",
                    Title = "Task 1",
                    Lease = new LeaseRecord
                    {
                        Token = "l1",
                        HolderAgentId = "stale-agent",
                        HolderModel = "claude",
                        AcquiredAtUtc = past.AddMinutes(-15),
                        ExpiresAtUtc = past
                    }
                }
            ]
        };
        state.Projects.Add(project);

        Boolean pruned = ProjectStore.PruneExpiredLeases(state, DateTimeOffset.UtcNow);
        AssertTrue(pruned, "Expired leases pruned");
        AssertEqual(0, project.ActiveSlots.Count, "Expired semaphore slot removed");
        AssertTrue(project.Assignments[0].Lease is null, "Expired assignment lease removed");
        AssertEqual(2, state.Events.Count, "Expiration events recorded");
    }

    private static void TestMcpJsonRpcProtocol()
    {
        String tempPath = CreateTempStatePath();
        try
        {
            ProjectStore store = new(tempPath);
            ProjectCoordinator coordinator = new(store);
            McpServer server = new(coordinator);

            JsonRpcResponse? initResponse = server.HandleMessage("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-03-26"}}""");
            AssertTrue(initResponse is not null && initResponse.Error is null, "Initialize succeeded");

            JsonRpcResponse? notifyResponse = server.HandleMessage("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");
            AssertTrue(notifyResponse is null, "Notifications produce no response");

            JsonRpcResponse? toolsResponse = server.HandleMessage("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""");
            if (toolsResponse?.Result is not JsonElement toolsResult)
            {
                throw new InvalidOperationException("Tools list failed.");
            }

            ToolsListResult? toolsList = JsonSerializer.Deserialize(toolsResult.GetRawText(), ProjectsJsonContext.Default.ToolsListResult);
            AssertEqual(18, toolsList?.Tools.Count ?? 0, "Expected 18 MCP tools");

            JsonRpcResponse? createResponse = server.HandleMessage("""{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"project_create","arguments":{"id":"mcp-test","name":"MCP Test","goal":"Verify protocol","agentId":"claude"}}}""");
            AssertTrue(createResponse is not null && createResponse.Error is null && createResponse.Result.HasValue, "Tool call project_create succeeded");

            JsonRpcResponse? resourceResponse = server.HandleMessage("""{"jsonrpc":"2.0","id":4,"method":"resources/read","params":{"uri":"projects://mcp-test"}}""");
            if (resourceResponse is null || resourceResponse.Error is not null || resourceResponse.Result is not JsonElement resourceResult)
            {
                throw new InvalidOperationException("Resource read failed.");
            }

            AssertTrue(resourceResult.GetRawText().Contains("MCP Test", StringComparison.Ordinal), "Resource contains project name");

            JsonRpcResponse? promptResponse = server.HandleMessage("""{"jsonrpc":"2.0","id":5,"method":"prompts/get","params":{"name":"project_briefing","arguments":{"projectId":"mcp-test","agentId":"gemini"}}}""");
            if (promptResponse is null || promptResponse.Error is not null || promptResponse.Result is not JsonElement promptResult)
            {
                throw new InvalidOperationException("Prompt get failed.");
            }

            AssertTrue(promptResult.GetRawText().Contains("Project Briefing: MCP Test", StringComparison.Ordinal), "Prompt briefing rendered");
        }
        finally
        {
            CleanupTempState(tempPath);
        }
    }

    private static void TestConcurrentWrites()
    {
        String tempPath = CreateTempStatePath();
        try
        {
            ProjectStore store = new(tempPath);
            ProjectCoordinator coordinator = new(store);
            coordinator.CreateProject("concurrent", "Concurrent", null, null, null, 16, null, null, "owner");

            Int32 workerCount = 12;
            Task[] tasks = new Task[workerCount];
            for (Int32 index = 0; index < workerCount; index++)
            {
                Int32 capturedIndex = index;
                tasks[index] = Task.Run(() =>
                {
                    ProjectStore workerStore = new(tempPath);
                    ProjectCoordinator workerCoordinator = new(workerStore);
                    workerCoordinator.AddNote(
                        "concurrent",
                        null,
                        "progress",
                        $"Worker {capturedIndex} note",
                        $"agent-{capturedIndex}");
                });
            }

            Task.WaitAll(tasks);

            ProjectDetailPayload finalState = coordinator.GetProject("concurrent", null, 50, false);
            AssertEqual(workerCount, finalState.Project.Notes.Count, "All concurrent notes persisted without loss");
        }
        finally
        {
            CleanupTempState(tempPath);
        }
    }

    private static String CreateTempStatePath()
    {
        String directory = Path.Combine(Path.GetTempPath(), $"projects-mcp-test-{Guid.NewGuid():N}");
        return Path.Combine(directory, "state.json");
    }

    private static void CleanupTempState(String stateFilePath)
    {
        String? directory = Path.GetDirectoryName(stateFilePath);
        if (!String.IsNullOrEmpty(directory) && Directory.Exists(directory))
        {
            try
            {
                Directory.Delete(directory, true);
            }
            catch (IOException)
            {
            }
        }
    }

    private static void AssertTrue(Boolean condition, String label)
    {
        if (!condition)
        {
            throw new InvalidOperationException($"Assertion failed: {label}");
        }
    }

    private static void AssertEqual<TValue>(TValue expected, TValue actual, String label)
    {
        if (!EqualityComparer<TValue>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException($"Assertion failed ({label}): expected '{expected}', got '{actual}'.");
        }
    }

    private static TException AssertThrows<TException>(Action action) where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException ex)
        {
            return ex;
        }

        throw new InvalidOperationException($"Expected exception {typeof(TException).Name} was not thrown.");
    }
}
