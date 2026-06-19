# Configuration

Configuration is layered, in increasing order of precedence:

1. **`appsettings.json`** (next to the executable) — the committed defaults.
2. **Environment variables** prefixed `TCA_` — per-machine / per-shell overrides.
3. **CLI flags** — per-invocation overrides (`--output`, `--glob`, `--repo`, `--parallelism`, `--resume`, …).

All settings live under the `TestConfidenceAgent` section and bind to the `AgentOptions`
class via the standard .NET options pattern.

## `appsettings.json`

```json
{
  "TestConfidenceAgent": {
    "RootPath": ".",
    "OutputPath": "./tca-output",
    "IncludeGlobs": [ "**" ],
    "ExcludeGlobs": [ "**/bin/**", "**/obj/**", "**/node_modules/**" ],
    "KeepWorktrees": false,
    "AddCoverletCollector": true,
    "CoverletCollectorVersion": "10.0.1",
    "RestorePreflight": true,
    "RestorePreflightTimeout": "00:02:00",
    "ProcessTimeout": "00:30:00"
  }
}
```

## Settings reference

| Key | Type | Default | Description |
| --- | --- | --- | --- |
| `RootPath` | string | `.` | Directory to scan when no `[root]` argument is given. |
| `OutputPath` | string | `./tca-output` | Where artifacts and the report are written. |
| `IncludeGlobs` | string[] | `["**"]` | Default include globs (overridden by `--glob`). |
| `ExcludeGlobs` | string[] | build/dep dirs | Default exclude globs (extended by `--exclude`). |
| `KeepWorktrees` | bool | `false` | Keep instrumentation worktrees for debugging. |
| `AddCoverletCollector` | bool | `true` | Inject `coverlet.collector` into worktree test projects that lack it, then measure coverage there (best-effort) when the baseline produced none. CPM-aware. Only edits the disposable worktree. |
| `CoverletCollectorVersion` | string | `10.0.1` | Version of coverlet.collector to inject. |
| `RestorePreflight` | bool | `true` | Probe `dotnet restore` before Stryker; skip (with reason) repos whose feed is unreachable instead of burning the full timeout. |
| `RestorePreflightTimeout` | TimeSpan | `00:02:00` | Short timeout for the restore preflight probe. |
| `MaxParallelism` | int | cores / 2 | Repositories processed concurrently (each is isolated). Override per-run with `--parallelism`. Concurrent Stryker runs each get `cores / MaxParallelism` test runners (`StrykerConcurrency`) so total CPU use stays near the core count. |
| `ProcessTimeout` | TimeSpan | `00:30:00` | Hard timeout for each test / Stryker process. Lower it (e.g. `00:08:00`) for big unattended runs so a slow integration suite can't stall a stage. |

## Environment variables

.NET configuration maps nested keys with `__` (double underscore). With the `TCA_`
prefix:

```bash
export TCA_TestConfidenceAgent__OutputPath=/tmp/tca
export TCA_TestConfidenceAgent__ProcessTimeout=00:08:00
export TCA_TestConfidenceAgent__MaxParallelism=12
export TCA_TestConfidenceAgent__RestorePreflightTimeout=00:01:30
```

## Tips for large estate runs

- Lower `ProcessTimeout` (e.g. 8 min) so a hung integration suite or unbuildable repo
  fails fast rather than stalling a stage.
- Keep `RestorePreflight` on so private-feed/unauthorized repos are skipped in seconds.
- Use `--resume` to continue an interrupted run without redoing completed work.
- Tune `--parallelism` to your machine; the per-Stryker `--concurrency` is derived from it.
