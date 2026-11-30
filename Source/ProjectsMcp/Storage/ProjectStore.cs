using System.Text.Json;
using ProjectsMcp.Models;
using ProjectsMcp.Serialization;

namespace ProjectsMcp.Storage;

public sealed class ProjectStore
{
    private const Int32 MaxStoredEvents = 5000;
    private const Int32 LockTimeoutMilliseconds = 10000;

    private readonly String _dataFilePath;
    private readonly String _lockFilePath;
    private readonly String _backupFilePath;
    private readonly SemaphoreSlim _processGate = new(1, 1);

    public ProjectStore(String dataFilePath)
    {
        if (String.IsNullOrWhiteSpace(dataFilePath))
        {
            throw new ArgumentException("Data file path must not be empty.", nameof(dataFilePath));
        }

        _dataFilePath = Path.GetFullPath(dataFilePath);
        _lockFilePath = $"{_dataFilePath}.lock";
        _backupFilePath = $"{_dataFilePath}.bak";
    }

    public String DataFilePath => _dataFilePath;

    public TResult ExecuteRead<TResult>(Func<WorkspaceState, TResult> reader)
    {
        _processGate.Wait();
        try
        {
            EnsureParentDirectory();
            using FileStream lockStream = AcquireCrossProcessLock();
            WorkspaceState state = LoadStateUnlocked();
            Boolean pruned = PruneExpiredLeases(state, DateTimeOffset.UtcNow);
            if (pruned)
            {
                SaveStateUnlocked(state);
            }

            return reader(state);
        }
        finally
        {
            _processGate.Release();
        }
    }

    public TResult ExecuteWrite<TResult>(Func<WorkspaceState, TResult> mutator)
    {
        _processGate.Wait();
        try
        {
            EnsureParentDirectory();
            using FileStream lockStream = AcquireCrossProcessLock();
            WorkspaceState state = LoadStateUnlocked();
            PruneExpiredLeases(state, DateTimeOffset.UtcNow);
            TResult result = mutator(state);
            TrimEventHistory(state);
            state.UpdatedAtUtc = DateTimeOffset.UtcNow;
            SaveStateUnlocked(state);
            return result;
        }
        finally
        {
            _processGate.Release();
        }
    }

    public static Boolean PruneExpiredLeases(WorkspaceState state, DateTimeOffset nowUtc)
    {
        Boolean changed = false;

        foreach (ProjectRecord project in state.Projects)
        {
            for (Int32 slotIndex = project.ActiveSlots.Count - 1; slotIndex >= 0; slotIndex--)
            {
                SemaphoreSlotRecord slot = project.ActiveSlots[slotIndex];
                if (slot.ExpiresAtUtc <= nowUtc)
                {
                    project.ActiveSlots.RemoveAt(slotIndex);
                    state.Revision++;
                    state.Events.Add(new EventRecord
                    {
                        Revision = state.Revision,
                        TimestampUtc = nowUtc,
                        ProjectId = project.Id,
                        Actor = "system",
                        EventType = "semaphore_expired",
                        Summary = $"Semaphore slot for {slot.AgentId} expired automatically."
                    });
                    changed = true;
                }
            }

            foreach (AssignmentRecord assignment in project.Assignments)
            {
                if (assignment.Lease is not null && assignment.Lease.ExpiresAtUtc <= nowUtc)
                {
                    String previousHolder = assignment.Lease.HolderAgentId;
                    assignment.Lease = null;
                    assignment.Version++;
                    assignment.UpdatedAtUtc = nowUtc;
                    assignment.UpdatedBy = "system";
                    state.Revision++;
                    state.Events.Add(new EventRecord
                    {
                        Revision = state.Revision,
                        TimestampUtc = nowUtc,
                        ProjectId = project.Id,
                        AssignmentId = assignment.Id,
                        Actor = "system",
                        EventType = "assignment_lease_expired",
                        Summary = $"Lease on assignment '{assignment.Title}' held by {previousHolder} expired automatically."
                    });
                    changed = true;
                }
            }
        }

        if (changed)
        {
            TrimEventHistory(state);
            state.UpdatedAtUtc = nowUtc;
        }

        return changed;
    }

    private static void TrimEventHistory(WorkspaceState state)
    {
        if (state.Events.Count > MaxStoredEvents)
        {
            Int32 removeCount = state.Events.Count - MaxStoredEvents;
            state.Events.RemoveRange(0, removeCount);
        }
    }

    private void EnsureParentDirectory()
    {
        String? directory = Path.GetDirectoryName(_dataFilePath);
        if (!String.IsNullOrEmpty(directory) && !Directory.Exists(directory))
        {
            Directory.CreateDirectory(directory);
        }
    }

    private FileStream AcquireCrossProcessLock()
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow.AddMilliseconds(LockTimeoutMilliseconds);
        Int32 delayMilliseconds = 10;

        while (true)
        {
            try
            {
                return new FileStream(_lockFilePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException)
            {
                if (DateTimeOffset.UtcNow >= deadline)
                {
                    throw new StoreException(
                        "storage_lock_timeout",
                        "Timed out waiting for exclusive access to the project state file.");
                }

                Thread.Sleep(delayMilliseconds);
                delayMilliseconds = Math.Min(delayMilliseconds * 2, 100);
            }
        }
    }

    private WorkspaceState LoadStateUnlocked()
    {
        String? candidatePath = null;
        if (File.Exists(_dataFilePath))
        {
            candidatePath = _dataFilePath;
        }
        else if (File.Exists(_backupFilePath))
        {
            candidatePath = _backupFilePath;
        }

        if (candidatePath is null)
        {
            return new WorkspaceState();
        }

        String rawJson = File.ReadAllText(candidatePath);
        if (String.IsNullOrWhiteSpace(rawJson))
        {
            return new WorkspaceState();
        }

        WorkspaceState? parsed = JsonSerializer.Deserialize(rawJson, ProjectsJsonContext.Default.WorkspaceState);
        if (parsed is null)
        {
            return new WorkspaceState();
        }

        parsed.Projects ??= [];
        parsed.Events ??= [];
        parsed.AgentCursors = parsed.AgentCursors is null
            ? new Dictionary<String, Int64>(StringComparer.OrdinalIgnoreCase)
            : new Dictionary<String, Int64>(parsed.AgentCursors, StringComparer.OrdinalIgnoreCase);

        foreach (ProjectRecord project in parsed.Projects)
        {
            project.Constraints ??= [];
            project.SharedState = project.SharedState is null
                ? new Dictionary<String, String>(StringComparer.Ordinal)
                : new Dictionary<String, String>(project.SharedState, StringComparer.Ordinal);
            project.Prompts ??= [];
            project.Assignments ??= [];
            project.Notes ??= [];
            project.ActiveSlots ??= [];

            foreach (AssignmentRecord assignment in project.Assignments)
            {
                assignment.DependsOn ??= [];
                assignment.Steps ??= [];
                assignment.Notes ??= [];
            }

            foreach (PromptRecord prompt in project.Prompts)
            {
                prompt.Tags ??= [];
            }

            foreach (SemaphoreSlotRecord slot in project.ActiveSlots)
            {
                slot.LockedScopes ??= [];
            }
        }

        return parsed;
    }

    private void SaveStateUnlocked(WorkspaceState state)
    {
        String tempPath = $"{_dataFilePath}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (FileStream stream = new(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, state, ProjectsIndentedJsonContext.Default.WorkspaceState);
                stream.Flush(true);
            }

            if (File.Exists(_dataFilePath))
            {
                File.Copy(_dataFilePath, _backupFilePath, true);
            }

            File.Move(tempPath, _dataFilePath, true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try
                {
                    File.Delete(tempPath);
                }
                catch (IOException)
                {
                }
            }
        }
    }
}
