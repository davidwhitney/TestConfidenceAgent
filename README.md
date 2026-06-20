# TestConfidenceAgent

A .NET 10 command-line agent that measures **test confidence** by running
[Stryker](https://stryker-mutator.io/) mutation testing across many repositories at
once. Point it at a directory, and it will discover every git repository underneath,
run each project's existing tests to establish a baseline, instrument the project for
mutation testing in an isolated git worktree, execute the mutants, and roll everything
up into a single HTML report.

Everything it does is **deterministic** — scanning, test execution, Stryker scaffolding,
mutation, and report generation are all plain procedural code. There is no LLM in the
pipeline: in practice the deterministic instrumentation handles every repository, and the
failures that occur (private feeds, old toolchains, missing tests) are environmental
rather than things a model would fix.

> **Why mutation testing?** Line coverage tells you which code ran during tests, not
> whether your tests would *catch a bug*. Stryker introduces small faults ("mutants")
> and checks whether your tests fail. The percentage of mutants your suite kills is a
> far better measure of how much confidence the suite actually provides.

---

## Features

- 🔎 **Repository discovery** — finds git repositories n-levels deep under a root.
- 🧪 **Per-suite baseline testing** — runs each test project (on the real working tree) so it knows which suites are green. Coverage is collected for suites referencing `coverlet.collector` (auto-detected, incl. via shared `Directory.Build.props`); for repos that lack it, the tool injects `coverlet.collector` (CPM-aware) during instrumentation and measures coverage as a best-effort pass — so you get coverage by default. In the default in-place mode the injection is reverted afterwards; with `--worktree` it only ever touches the disposable checkout. When coverage truly can't be produced, the report says why.
- 🚦 **Baseline-driven mutation** — only green suites drive the mutation run (Stryker gives up on a red suite); failing/infra-bound suites are **excluded and flagged in the report**, and the maximum set of passing suites is applied to each mutated project.
- 🛠️ **In-place by default** — instrumentation and mutation run on the repository checkout itself, so builds see the uncommitted/generated files they need. The tool scaffolds Stryker (tool manifest, config, coverlet injection) and **cleans up after itself** — reverting the injected references and deleting the files and `StrykerOutput` it created. Pass `--worktree` to instead isolate each project in a disposable `git worktree` (cleaned up automatically) when the repos build cleanly from a pristine checkout.
- ⚙️ **Deterministic Stryker setup** — tool manifest, a current `dotnet-stryker` (forced from nuget.org so private feeds don't break it), and `stryker-config.json` are all generated procedurally.
- 🚀 **Restore preflight** — a cheap `dotnet restore` probe skips repos whose NuGet feed is unreachable in seconds, instead of letting Stryker burn the full timeout.
- 🏅 **Confidence scorecard** — a coverage-gated 0–100 grade per project: `mutation score × line coverage`, so a strong suite over a thin slice of code can't earn a good grade.
- 📊 **Rolled-up HTML report** — one self-contained file with an estate overview (grade distribution, strongest/weakest projects), a deep-linked repository index, the scorecard, raw coverage, per-suite breakdown, exclusion flags, and per-source-project mutation scores.
- 🔬 **Mutant visualization** — three layers, all generated offline from the collected reports and deep-linked from the report: (1) **estate-level analytics** — survived-mutants-by-type and survivor hotspots across the whole estate; (2) a **custom per-repo mutant view** (`mutants-view.html`) — file list ranked by survivors, source with clickable mutants showing the original→replacement diff; (3) the **official** merged [`mutation-testing-elements`](https://github.com/stryker-mutator/mutation-testing-elements) explorer (`mutants.html`). Raw `.json` reports are collected too.
- ♻️ **Report-only mode** — re-render the report from an existing output directory without re-running anything, so you can iterate on the report after long runs.
- 🎯 **Glob scoping** — every command can be narrowed to a subset of repositories with standard glob patterns.
- ⚡ **Parallel across repositories** — repos are processed concurrently (`--parallelism`, default = half the cores); concurrent Stryker runs share the cores via `--concurrency` so the machine isn't oversubscribed.
- ⏯️ **Resumable** — `--resume` skips repositories/projects whose result is already in the output dir, so an interrupted run (or a deliberate stop) continues from where it left off instead of starting over.

## The confidence scorecard

Each project gets a **confidence** rating (0–100 + letter grade). Because the goal is a
*confidence* number — not just a test-quality number — the score is **coverage-gated**:

```
confidence = mutation score % × line coverage %
```

This is the share of the codebase that is **both exercised by tests and resistant to
mutation**. Killing every mutant on a 10%-covered sliver gives `100 × 10% = 10` (an F),
not an A — low coverage drags the grade down hard no matter how good the covered tests are.

| Grade | Effective coverage | Roughly |
| --- | --- | --- |
| A | ≥ 80 | ~90% coverage × ~90% mutation |
| B | ≥ 60 | ~85% × ~70% |
| C | ≥ 40 | ~70% × ~57% |
| D | ≥ 25 | |
| F | < 25 | |

Coverage is **required** for a grade: a project whose coverage was never measured is marked
**Unrated** rather than scored leniently (enable `AddCoverletCollector`, on by default, so the
baseline collects it). Mutation score and line coverage are shown as separate components, and
test pass rate plus any exclusions appear alongside the score — e.g.
*"Excluded 'Service.Tests.Integration': baseline failing (1 failed) — excluded from mutation"* —
so you can see exactly where failing tests left a confidence gap.

## Requirements

- [.NET 10 SDK](https://dotnet.microsoft.com/) (the tool targets `net10.0`).
- `git` 2.x on the `PATH` (used for worktrees).
- For .NET targets: nothing extra — the Stryker dotnet tool is installed per-worktree automatically.
- For JavaScript/TypeScript targets: Node.js + `npx` (Vitest/Jest baseline runs).
- Access to any private NuGet feeds the target repos use (the restore preflight will flag and skip repos it can't restore).

## Quick start

```bash
# Build
dotnet build

# See every command
dotnet run --project src/TestConfidenceAgent -- --help

# List the repositories under a directory
dotnet run --project src/TestConfidenceAgent -- index ~/dev

# Run the whole pipeline over one repo and open the report
dotnet run --project src/TestConfidenceAgent -- evaluate ~/dev --repo my-service
open ./tca-output/report/index.html

# Re-render the report later without re-running tests/Stryker
dotnet run --project src/TestConfidenceAgent -- report ./tca-output
```

## Commands

`TestConfidenceAgent` follows the **command pattern** — each stage is a standalone
command you can run by hand, and `evaluate` simply composes them. See
[docs/COMMANDS.md](docs/COMMANDS.md) for the full reference.

| Command | What it does |
| --- | --- |
| `index` | Scan the root and list detected repositories and their projects (writes `index.json`). |
| `test` | Detect each project's framework and run its tests, collecting a baseline report. |
| `instrument` | Create a worktree and deterministically scaffold Stryker (+ coverlet injection). |
| `mutate` | Run Stryker mutation testing against the instrumented worktrees and collect results. |
| `report` | Render the HTML report from an existing output directory (no scan/test). |
| `evaluate` | The full pipeline: `index → test → instrument → mutate → report`. |

Every command accepts a `[root]` argument and these common options:

| Option | Description |
| --- | --- |
| `-o, --output <DIR>` | Output directory for artifacts and reports (default `./tca-output`). |
| `-g, --glob <PATTERN>` | Glob (relative to root) selecting repositories. Repeatable. |
| `--exclude <PATTERN>` | Glob to exclude. Repeatable. |
| `-r, --repo <SLUG_OR_PATH>` | Narrow to a single repository. |
| `-p, --parallelism <N>` | Repositories to process concurrently (default = half the CPU cores). |
| `--resume` | Skip repos/projects already recorded in the output dir; resume an interrupted run. |
| `--report-only` | (`evaluate`) Skip work and only re-render the HTML report. |

## Output layout

```
tca-output/
├─ run-manifest.json          # run metadata (root, repo count, timestamps)
├─ index.json                 # discovered repositories
├─ repos/
│  └─ <repo-slug>/
│     ├─ baseline/            # TRX / Vitest / Jest reports
│     ├─ stryker/             # collected mutation-report.json
│     ├─ worktree/            # isolated checkout used for instrumentation
│     └─ repo-result.json     # rolled-up per-repo result
└─ report/
   └─ index.html              # the final report
```

## Configuration

Settings come from `appsettings.json`, environment variables (prefix `TCA_`), and CLI
flags — in increasing order of precedence. See
[docs/CONFIGURATION.md](docs/CONFIGURATION.md).

```bash
# Example: tune timeouts/parallelism for a big run via environment variables
export TCA_TestConfidenceAgent__ProcessTimeout=00:08:00
export TCA_TestConfidenceAgent__MaxParallelism=12
dotnet run --project src/TestConfidenceAgent -- evaluate ~/dev
```

## Architecture

A short tour of the command pattern, DI wiring and the data flow is in
[docs/ARCHITECTURE.md](docs/ARCHITECTURE.md).

## Development

```bash
dotnet build           # build everything
dotnet test            # run unit + component tests
```

- **Unit tests** (`tests/TestConfidenceAgent.Tests`) cover discovery, globbing, parsers,
  runners, report rolling, coverage/confidence and coverlet injection with a mocked process runner.
- **Component tests** (`tests/TestConfidenceAgent.ComponentTests`) drive the full
  pipeline end-to-end against fixture repositories using a simulated toolchain, so they
  are fast, deterministic and need no network or external tools.

## License

See the repository for license details.
