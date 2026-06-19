# Command reference

All commands are invoked as:

```bash
dotnet run --project src/TestConfidenceAgent -- <command> [root] [options]
# or, once published:
TestConfidenceAgent <command> [root] [options]
```

`[root]` defaults to the configured `RootPath` (or the current directory). Run
`TestConfidenceAgent <command> --help` for inline help on any command.

## Common options

These apply to the scanning commands (`index`, `test`, `instrument`, `mutate`, `evaluate`):

| Option | Default | Description |
| --- | --- | --- |
| `-o, --output <DIR>` | `./tca-output` | Output directory for artifacts and reports. |
| `-g, --glob <PATTERN>` | `**` | Glob (relative to root) selecting repositories. Repeatable. |
| `--exclude <PATTERN>` | build/dep folders | Glob to exclude. Repeatable. |

The pipeline commands (`test`, `instrument`, `mutate`, `evaluate`) additionally accept:

| Option | Description |
| --- | --- |
| `-r, --repo <SLUG_OR_PATH>` | Narrow to one repository by slug or relative path. |
| `-p, --parallelism <N>` | Repositories to process concurrently (default = half the CPU cores). |
| `--resume` | Skip repos/projects already recorded in the output dir; resume an interrupted run. |

---

## `index`

Scan the root for git repositories and list detected .NET / TypeScript projects.
Writes `index.json` and prints a table.

```bash
TestConfidenceAgent index ~/dev
TestConfidenceAgent index ~/dev --glob 'team-*/**' --exclude '**/sandbox/**'
```

Output (per repository): relative path, slug (used for the output subfolder), and the
detected projects as `Kind/TestFramework` pairs.

## `test`

Detect each project's test framework and run it, collecting a baseline report into
`repos/<slug>/baseline/`:

- **.NET** → `dotnet test --logger trx` → `dotnet-baseline.trx`
- **Vitest** → `npx vitest run --reporter=json` → `vitest-baseline.json`
- **Jest** → `npx jest --json` → `jest-baseline.json`

```bash
TestConfidenceAgent test ~/dev --repo my-service
```

A non-zero test exit code (failing tests) is still recorded as a valid baseline; only a
missing report counts as a failure.

## `instrument`

Create an isolated `git worktree` under `repos/<slug>/worktree/` and **deterministically**
scaffold Stryker for each .NET project: ensure a tool manifest, install a current
`dotnet-stryker` (from nuget.org), inject `coverlet.collector` where missing, and write
`stryker-config.json` (reporters: json, html, progress). Fully deterministic — no LLM.

```bash
TestConfidenceAgent instrument ~/dev --repo my-service
```

> TypeScript projects are detected and recorded, but Stryker-JS instrumentation is not
> yet automated and is reported as skipped-with-reason.

## `mutate`

Run Stryker mutation testing against the instrumented worktree(s), locate the produced
`mutation-report.json`, copy it into `repos/<slug>/stryker/`, and record the mutation
score (killed / valid).

```bash
TestConfidenceAgent mutate ~/dev --repo my-service
```

If no worktree is present (instrument not run), it falls back to operating in place and
warns.

## `report`

Render the HTML report from an **existing** output directory. This is the report-only
override — it performs no scanning, testing or instrumentation, so you can iterate
quickly on the report after a long run.

```bash
TestConfidenceAgent report ./tca-output
```

Writes `report/index.html`.

## `evaluate`

The full pipeline: `index → test → instrument → mutate → report`, scoped by the common
options and `--repo`. Persists a `run-manifest.json` up front (so `--report-only` works
even if a later stage fails) and stamps completion at the end.

```bash
# Full run over everything under a root
TestConfidenceAgent evaluate ~/dev

# Scope to a team, with more parallelism
TestConfidenceAgent evaluate ~/dev --glob 'team-a/**' --parallelism 12

# Just regenerate the report from a previous run
TestConfidenceAgent evaluate --report-only -o ./tca-output
```

## Exit codes

`0` on success. Spectre.Console.Cli returns a non-zero code for argument/parse errors.
Individual stage failures (a failing baseline, a Stryker run that produced no report) are
recorded in the per-repo result and surfaced in the report rather than aborting the whole
run.
