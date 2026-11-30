# projects-mcp

**A local Model Context Protocol server for sharing project state, prompts, progression, and semaphore-based coordination across AI models.**

`projects-mcp` gives Claude, ChatGPT, Gemini, and any other MCP-compatible assistant one persistent local workspace. Every project, prompt, assignment, progression step, handoff note, and concurrency lease is stored in a cross-process locked state file so state is never lost between sessions and multiple models can collaborate on the same project safely.

## Highlights

- Persistent local storage for projects, shared state, constraints, reusable prompts, assignments, steps, and handoff notes
- Semaphore-based concurrency control with configurable per-project agent limits, automatic lease expiration, exclusive assignment locks, and overlapping scope conflict detection
- Optimistic concurrency (`expectedVersion`) and per-agent update cursors (`pendingUpdates`) so every model receives changes made by other models
- Dual MCP transports (`stdio` and local Streamable HTTP with optional bearer token authentication) backed by the same cross-process locked state file
- Built on .NET 11 with Native AOT compilation, full trimming, and source-generated JSON serialization with zero external runtime dependencies

## Repository

- [`Source/ProjectsMcp`](Source/ProjectsMcp): MCP server, coordination engine, cross-process store, and `stdio`/HTTP transports
- [`Source/ProjectsMcp.Tests`](Source/ProjectsMcp.Tests): self-contained unit, protocol, and concurrency test suite
- [`projects-mcp.slnx`](projects-mcp.slnx): solution file

## Build and run

Requires the .NET 11 SDK (see [`global.json`](global.json)).

```sh
dotnet build projects-mcp.slnx -c Release
dotnet run --project Source/ProjectsMcp.Tests/ProjectsMcp.Tests.csproj -c Release
```

Run over `stdio` (default):

```sh
dotnet run --project Source/ProjectsMcp/ProjectsMcp.csproj -c Release
```

Run over local HTTP:

```sh
dotnet run --project Source/ProjectsMcp/ProjectsMcp.csproj -c Release -- --http --host 127.0.0.1 --port 3847
```

## Native AOT publishing

```sh
dotnet publish Source/ProjectsMcp/ProjectsMcp.csproj -c Release -r win-x64
```

Replace `win-x64` with `linux-x64`, `linux-arm64`, or `osx-arm64` for other platforms. The executable project enables Native AOT, full trimming, reflection-disabled JSON serialization, and source-generated JSON metadata.

## Client configuration

### Local `stdio` clients

Point Claude Desktop, Claude Code, Antigravity, Gemini CLI, Codex CLI, or Cursor to the published binary (all clients share the same default state file automatically):

```json
{
  "mcpServers": {
    "projects-mcp": {
      "command": "/path/to/projects-mcp",
      "args": []
    }
  }
}
```

### Local HTTP mode

Launch a single local HTTP endpoint (`/mcp` and `/health`) with optional bearer token protection:

```sh
projects-mcp --http --host 127.0.0.1 --port 3847 --token your-secret-token
```

### CLI options and environment variables

| Option | Environment variable | Default | Description |
| --- | --- | --- | --- |
| `--stdio` | — | enabled | Run MCP over standard input/output |
| `--http` | — | disabled | Run MCP over HTTP (`/mcp` and `/health`) |
| `--host <address>` | — | `127.0.0.1` | Bind address for HTTP mode |
| `--port <number>` | — | `3847` | Bind port for HTTP mode |
| `--data <path>` | `PROJECTS_MCP_DATA` | OS user data directory | Path to the persistent JSON state file |
| `--token <secret>` | `PROJECTS_MCP_TOKEN` | none | Optional bearer token for HTTP requests |

Default state file paths:

- Windows: `%LOCALAPPDATA%\projects-mcp\state.json`
- Linux: `$XDG_DATA_HOME/projects-mcp/state.json` or `~/.local/share/projects-mcp/state.json`
- macOS: `~/.local/share/projects-mcp/state.json`

## Coordination model

- **Semaphore permits:** Each project defines `maxConcurrentAgents`. Models call `semaphore_acquire` with a unique `agentId`, optional exclusive `scopes` (such as `src/auth`), and a TTL (`leaseMinutes`). Overlapping scopes and full capacity are rejected with details of the current holder and expiry time.
- **Exclusive assignment leases:** Models call `assignment_claim` before editing an assignment or its steps. Unmet `dependsOn` assignments block claiming unless explicitly overridden. When finished or pausing, `assignment_release` frees the lease and records a handoff note.
- **Optimistic concurrency:** Passing `expectedVersion` on updates prevents silent overwrites; stale writes return a `version_conflict` error with the current version and recent events.
- **Automatic update delivery:** Every mutation appends to the revision log. Calls passing `agentId` return `pendingUpdates` containing all changes made by other agents since that agent's last synchronized revision.

## Tools

| Tool | Purpose |
| --- | --- |
| `project_list` | List projects with progression summaries and active semaphore counts |
| `project_create` | Create a project with goal, constraints, capacity, and initial shared state |
| `project_get` | Fetch full project state, prompts, assignments, steps, locks, and `pendingUpdates` |
| `project_update` | Update project metadata, constraints, concurrency limit, or `sharedState` |
| `project_delete` | Delete a project |
| `semaphore_acquire` | Acquire or renew a project semaphore permit and optional exclusive scopes |
| `semaphore_renew` | Extend lease TTL on active semaphore slots and assignment leases |
| `semaphore_release` | Release a semaphore permit and optionally release held assignments |
| `semaphore_status` | Inspect active permits, remaining capacity, locked scopes, and assignment leases |
| `assignment_create` | Create an assignment with priority, preferred model, dependencies, and steps |
| `assignment_update` | Update assignment details or status with lease and version enforcement |
| `assignment_claim` | Claim an exclusive lease on an assignment |
| `assignment_release` | Release an assignment lease with optional next status and handoff note |
| `step_upsert` | Add or update a progression step and recompute completion percentage |
| `prompt_upsert` | Create or update a shared prompt stored on a project |
| `prompt_delete` | Delete a stored prompt from a project |
| `note_add` | Append a `handoff`, `decision`, `progress`, `blocker`, or `review` note |
| `updates_pull` | Pull events since a revision or agent cursor and optionally advance the cursor |

## Resources and prompts

- `projects://index`: JSON summary of all projects and progression
- `projects://{projectId}`: complete project state snapshot
- `projects://{projectId}/prompts`: all shared prompts for a project
- `projects://{projectId}/events`: recent project changelog
- `projects://{projectId}/semaphore`: active semaphore slots and assignment leases
- Prompt `project_briefing`: generates a full onboarding briefing for a project
- Prompt `assignment_handoff`: generates a structured handoff summary for an assignment

## License

projects-mcp is released under the [MIT License](LICENSE) by [Open System Query](https://opensystemquery.nl/).
