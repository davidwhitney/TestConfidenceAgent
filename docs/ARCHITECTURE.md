# Architecture

TestConfidenceAgent is a .NET 10 console application built around the **command pattern**
(work decomposition) and the standard **Service Collection / options** dependency-injection
model. It is fully deterministic — no LLM in the pipeline.

## High-level flow

```
            ┌──────────────────────────── evaluate ────────────────────────────┐
            │                                                                   │
  index ───▶│  test ──▶  instrument ──▶  mutate  ──▶  report                    │
  (scan)    │ (baseline) (worktree +    (run Stryker)  (roll up → HTML)         │
            │            Stryker setup)                                         │
            └───────────────────────────────────────────────────────────────────┘
                                  │
                                  ▼
                       tca-output/ (per-repo artifacts + report)
```

Each arrow is an independent command that reads/writes the shared output directory, so
any stage can be run on its own and re-run without repeating the others.

## Layers

```
src/TestConfidenceAgent
├─ Program.cs                  Composition root: configuration + DI + Spectre CommandApp
├─ ServiceCollectionExtensions Registers every service (used by app and component tests)
├─ Cli/                        Spectre.Console.Cli adapter layer
│  ├─ TypeRegistrar/Resolver   Bridges MS.Extensions.DependencyInjection ↔ Spectre
│  ├─ AnsiProgressReporter     IProgressReporter rendered with Spectre
│  ├─ Settings/                CommandSettings (args, options, glob/parallelism resolution)
│  └─ Commands/                Thin AsyncCommand wrappers that call the core commands
└─ Core/                       Framework-independent application logic (fully testable)
   ├─ Commands/                The command pattern (ICommand<TRequest,TResult>) + ParallelRepos
   ├─ Discovery/               RepositoryScanner, ProjectDetector, GlobScope, Locator
   ├─ Testing/                 ITestRunner + Dotnet/JS runners + selector + CoverletInjector
   ├─ Worktree/                GitWorktreeManager
   ├─ Stryker/                 StrykerRunner (deterministic scaffold + restore preflight + mutation)
   ├─ Reporting/               Parsers, aggregator, confidence, HTML renderer, output layout
   ├─ Process/                 IProcessRunner abstraction over external processes
   └─ Configuration/           AgentOptions (bound via the options pattern)
```

The **Cli layer is a thin shell**. It parses arguments into a request object, resolves
the matching core command from DI, and renders results. All real behaviour lives in
`Core/`, which has no dependency on Spectre — that is what makes the commands unit- and
component-testable in isolation.

## The command pattern

```csharp
public interface ICommand<in TRequest, TResult>
{
    Task<TResult> ExecuteAsync(TRequest request, IProgressReporter progress, CancellationToken ct);
}
```

| Core command | Request | Responsibility |
| --- | --- | --- |
| `RepositoryIndexCommand` | `RepositoryIndexRequest` | Scan + classify, write `index.json`. |
| `DetectAndExecuteTestsCommand` | `DetectAndExecuteTestsRequest` | Pick a runner, run baseline tests, collect reports. |
| `InstrumentCommand` | `InstrumentRequest` | Worktree + deterministic Stryker scaffold + coverlet injection. |
| `ExecuteMutantsCommand` | `ExecuteMutantsRequest` | Run Stryker, parse + collect `mutation-report.json`. |
| `RenderReportCommand` | `RenderReportRequest` | Aggregate output → self-contained HTML. |
| `EvaluateCommand` | `EvaluateRequest` | Compose all of the above (or `--report-only`). |

`EvaluateCommand` **composes** the other commands rather than duplicating logic, so the
pipeline and the standalone commands can never drift apart.

Progress is reported through `IProgressReporter`, an abstraction with a Spectre.Console
implementation for the CLI and recording/no-op implementations for tests — so the core
never talks to the console directly.

## Parallelism

Repositories are processed concurrently via `ParallelRepos.RunAsync` (a `Parallel.ForEachAsync`
wrapper) in the test, instrument and mutate commands. Each repo is fully isolated — its own
git worktree and per-slug output folder — so repo-level is the natural, safe unit of
parallelism. `MaxParallelism` (default cores/2, `--parallelism` to override) bounds the
fan-out, and each concurrent Stryker run is capped at `cores / parallelism` test runners via
Stryker's `--concurrency`, keeping total CPU near the core count instead of oversubscribing.
`AnsiProgressReporter` is lock-guarded so interleaved output from parallel repos stays atomic.

## Deterministic instrumentation

`InstrumentCommand` is entirely procedural — there is no LLM:

1. `git worktree add` an isolated checkout.
2. `StrykerRunner.ScaffoldDotNetAsync` ensures a tool manifest and a current `dotnet-stryker`
   (forced from nuget.org so a repo's private feed can't break the install), and writes a
   `stryker-config.json` with the json/html/progress reporters.
3. `CoverletInjector` adds `coverlet.collector` (CPM-aware) to worktree test projects that lack it.

If scaffolding genuinely can't complete, the project is recorded as failed-with-reason — the
real-world failures (private feeds, old toolchains, missing tests) are environmental, so there
is nothing for a model to repair.

## Resumability and preflight

Every stage skips work already recorded in the output dir when `--resume` is passed, so an
interrupted bulk run continues instead of restarting. Before each (expensive) Stryker run,
`StrykerRunner.RestorePreflightAsync` runs a short `dotnet restore` probe; if a repo's feed is
unreachable it is skipped in seconds with a clear reason rather than burning the full timeout.

## Dependency injection

`Program.cs` builds an `IServiceCollection`, calls `AddTestConfidenceAgent`, and wraps it
in a `TypeRegistrar` that Spectre.Console.Cli uses to construct commands. The very same
`AddTestConfidenceAgent` is used by the component tests, which simply override
`IProcessRunner` with a simulated toolchain — exercising real wiring without real tools.

## Process execution

Everything external goes through `IProcessRunner`, a small async wrapper over
`System.Diagnostics.Process` with streamed output, a hard timeout and cancellation. In
tests it is replaced by a scripted fake, which is what keeps the suite fast and
hermetic.

## Output and reporting

`OutputLayout` centralises the on-disk structure; `RepoResultStore` merges each stage's
contribution into a per-repo `repo-result.json`; `ReportAggregator` reads the tree back
into a `RunReport`; and `HtmlReportRenderer` turns it into one inline-CSS HTML file with the
confidence scorecard, coverage, per-suite breakdown and per-project mutation scores. Because
the report is produced purely from the output directory, `report` / `--report-only` can
regenerate it at any time with no scanning or testing.
