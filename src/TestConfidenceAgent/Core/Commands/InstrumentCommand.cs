using TestConfidenceAgent.Core.Abstractions;
using TestConfidenceAgent.Core.Configuration;
using TestConfidenceAgent.Core.Discovery;
using TestConfidenceAgent.Core.Reporting;
using TestConfidenceAgent.Core.Reporting.Models;
using TestConfidenceAgent.Core.Stryker;
using TestConfidenceAgent.Core.Testing;
using TestConfidenceAgent.Core.Worktree;
using Microsoft.Extensions.Options;

namespace TestConfidenceAgent.Core.Commands;

/// <summary>
/// Prepares a repository for mutation testing. For each project it creates an isolated
/// git worktree and runs the deterministic Stryker scaffolding (tool manifest, tool
/// install, config generation) plus optional coverlet injection. Instrumentation is fully
/// deterministic; if scaffolding cannot be completed the project is recorded as failed.
/// </summary>
public sealed class InstrumentCommand(
    RepositoryLocator locator,
    GitWorktreeManager worktreeManager,
    StrykerRunner strykerRunner,
    CoverletInjector coverletInjector,
    TestRunnerSelector testRunnerSelector,
    IOptions<AgentOptions> options) : ICommand<InstrumentRequest, IReadOnlyList<RepoResult>>
{
    private readonly AgentOptions _options = options.Value;

    private static BaselineResult? GetBaseline(RepoResult result, DetectedProject project) =>
        result.Projects.FirstOrDefault(p => p.Path == project.Path && p.Kind == project.Kind)?.Baseline;

    private static BaselineResult EmptyBaseline(DetectedProject project) => new()
    {
        Kind = project.Kind,
        Framework = project.TestFramework,
        Status = StageStatus.Skipped,
    };

    /// <summary>
    /// Run the test suite in the worktree purely to capture code coverage. Only the coverage
    /// figure is used; pass/fail is irrelevant here (the authoritative baseline already ran on
    /// the real working tree), so missing-from-worktree files don't matter.
    /// </summary>
    private async Task<CoverageResult?> MeasureCoverageAsync(
        DetectedProject project, string worktreePath, OutputLayout layout, string slug,
        IProgressReporter progress, CancellationToken cancellationToken)
    {
        var runner = testRunnerSelector.Select(project);
        if (runner is null)
        {
            return null;
        }

        progress.Info("  Measuring coverage in the coverlet-injected worktree");
        try
        {
            var result = await runner.RunAsync(new TestExecutionContext
            {
                Project = project,
                WorkingDirectory = worktreePath,
                OutputDirectory = Path.Combine(layout.RepoDirectory(slug), "coverage"),
            }, progress, cancellationToken);

            if (result.Coverage is not null)
            {
                progress.Success($"  Coverage measured: {result.Coverage.LinePercent}% line");
            }
            return result.Coverage;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            progress.Warn($"  Coverage measurement skipped: {ex.Message}");
            return null;
        }
    }

    public async Task<IReadOnlyList<RepoResult>> ExecuteAsync(
        InstrumentRequest request,
        IProgressReporter progress,
        CancellationToken cancellationToken = default)
    {
        var layout = new OutputLayout(request.OutputPath);
        layout.EnsureRoot();
        var store = new RepoResultStore(layout);

        var repositories = locator.Resolve(request.RootPath, request.Scope, request.RepoFilter);
        progress.Step($"Instrumenting {repositories.Count} repositor(y/ies) ({_options.MaxParallelism} in parallel)");

        return await ParallelRepos.RunAsync(repositories, _options.MaxParallelism, async (repo, cancellationToken) =>
        {
            layout.EnsureRepoDirectories(repo.Slug);
            var repoResult = store.Load(repo);

            foreach (var project in repo.Projects.Where(p => p.Kind == ProjectKind.DotNet))
            {
                // Resume: skip a project already instrumented in a previous run.
                if (request.Resume &&
                    repoResult.Projects.FirstOrDefault(p => p.Path == project.Path && p.Kind == project.Kind)?.Instrumentation is not null)
                {
                    progress.Info($"{repo.RelativePath} / {project.Name}: already instrumented — skipping (resume)");
                    continue;
                }

                progress.Step($"{repo.RelativePath} / {project.Name}");
                var instrumentation = await InstrumentProjectAsync(repo, project, layout, progress, cancellationToken);
                repoResult = store.Upsert(repoResult, project, p => p with { Instrumentation = instrumentation });

                // Best-effort: if the baseline produced no coverage (e.g. the repo didn't reference
                // coverlet.collector), measure it now in the coverlet-injected working tree. This
                // never affects the authoritative green/red baseline — coverlet records coverage for
                // the tests that run regardless of pass/fail — so it can't corrupt results.
                if (_options.AddCoverletCollector
                    && instrumentation is { Status: StageStatus.Succeeded, WorktreePath: not null }
                    && GetBaseline(repoResult, project)?.Coverage is null)
                {
                    var coverage = await MeasureCoverageAsync(
                        project, instrumentation.WorktreePath, layout, repo.Slug, progress, cancellationToken);
                    if (coverage is not null)
                    {
                        repoResult = store.Upsert(repoResult, project, p => p with
                        {
                            Baseline = (p.Baseline ?? EmptyBaseline(project)) with { Coverage = coverage, CoverageNote = null },
                        });
                    }
                }
            }

            foreach (var project in repo.Projects.Where(p => p.Kind == ProjectKind.JavaScript))
            {
                progress.Warn($"{repo.RelativePath} / {project.Name}: JS Stryker instrumentation not yet automated; skipped");
                repoResult = store.Upsert(repoResult, project, p => p with
                {
                    Instrumentation = new InstrumentationResult
                    {
                        Status = StageStatus.Skipped,
                        Message = "Stryker-JS instrumentation is detected but not yet automated.",
                    },
                });
            }

            store.Save(repoResult);
            return repoResult;
        }, cancellationToken);
    }

    private async Task<InstrumentationResult> InstrumentProjectAsync(
        DiscoveredRepository repo,
        DetectedProject project,
        OutputLayout layout,
        IProgressReporter progress,
        CancellationToken cancellationToken)
    {
        // By default operate in place on the real checkout — a fresh worktree omits
        // uncommitted/generated files some builds need. Opt into an isolated worktree
        // with UseWorktree; if that creation fails we still fall back to in place.
        string workPath;
        bool worktreeCreated;
        if (_options.UseWorktree)
        {
            var worktreePath = Path.Combine(layout.RepoDirectory(repo.Slug), "worktree");
            var handle = await worktreeManager.CreateAsync(repo.Path, worktreePath, progress, cancellationToken);
            workPath = handle.Path;
            worktreeCreated = handle.Created;
        }
        else
        {
            workPath = repo.Path;
            worktreeCreated = false;
        }

        var inPlace = !worktreeCreated;

        // Deterministic scaffolding first.
        var scaffold = await strykerRunner.ScaffoldDotNetAsync(workPath, progress, cancellationToken);

        if (scaffold.Success)
        {
            var steps = scaffold.Steps.ToList();
            // Files to restore on in-place cleanup: any pre-existing file the scaffold edited
            // (e.g. a tool manifest we added Stryker to) plus the coverlet-injected test projects.
            var revertFiles = new List<string>(scaffold.ModifiedFiles);

            // Inject coverlet.collector into the test projects so the baseline run produces
            // coverage by default. In worktree mode these edits are thrown away with the worktree;
            // in place we record them so the mutation phase can revert them afterwards.
            if (_options.AddCoverletCollector)
            {
                var injected = coverletInjector.Ensure(workPath, _options.CoverletCollectorVersion);
                if (injected.ProjectNames.Count > 0)
                {
                    steps.Add($"Injected coverlet.collector into {injected.ProjectNames.Count} test project(s) for baseline coverage");
                    progress.Info($"  Added coverlet.collector to: {string.Join(", ", injected.ProjectNames)}");
                    revertFiles.AddRange(injected.ModifiedFiles);
                }
            }

            progress.Success($"  Scaffolded deterministically ({steps.Count} steps){(inPlace ? " in place" : "")}");
            return new InstrumentationResult
            {
                Status = StageStatus.Succeeded,
                WorktreeCreated = worktreeCreated,
                InPlace = inPlace,
                WorktreePath = workPath,
                CleanupFiles = inPlace ? scaffold.CreatedFiles : [],
                RevertProjectFiles = inPlace ? revertFiles : [],
                DeterministicSteps = steps,
            };
        }

        progress.Error($"  Deterministic scaffolding failed: {scaffold.Message}");
        return new InstrumentationResult
        {
            Status = StageStatus.Failed,
            WorktreeCreated = worktreeCreated,
            InPlace = inPlace,
            WorktreePath = workPath,
            CleanupFiles = inPlace ? scaffold.CreatedFiles : [],
            DeterministicSteps = scaffold.Steps,
            Message = scaffold.Message,
        };
    }
}
