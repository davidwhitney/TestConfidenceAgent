using Microsoft.Extensions.Options;
using TestConfidenceAgent.Core.Abstractions;
using TestConfidenceAgent.Core.Configuration;
using TestConfidenceAgent.Core.Discovery;
using TestConfidenceAgent.Core.Reporting;
using TestConfidenceAgent.Core.Reporting.Models;
using TestConfidenceAgent.Core.Stryker;
using TestConfidenceAgent.Core.Worktree;

namespace TestConfidenceAgent.Core.Commands;

/// <summary>
/// Runs the Stryker mutation pass against each instrumented worktree, parses the
/// resulting mutation-report.json, copies it into the repository's output folder, and
/// records the mutation score. Assumes <see cref="InstrumentCommand"/> has already run.
/// After collecting results it removes the worktree (unless <c>KeepWorktrees</c> is set)
/// so long runs don't accumulate large isolated checkouts on disk.
/// </summary>
public sealed class ExecuteMutantsCommand(
    RepositoryLocator locator,
    StrykerRunner strykerRunner,
    StrykerReportParser reportParser,
    GitWorktreeManager worktreeManager,
    IOptions<AgentOptions> options) : ICommand<ExecuteMutantsRequest, IReadOnlyList<RepoResult>>
{
    private readonly AgentOptions _options = options.Value;

    public async Task<IReadOnlyList<RepoResult>> ExecuteAsync(
        ExecuteMutantsRequest request,
        IProgressReporter progress,
        CancellationToken cancellationToken = default)
    {
        var layout = new OutputLayout(request.OutputPath);
        layout.EnsureRoot();
        var store = new RepoResultStore(layout);

        var repositories = locator.Resolve(request.RootPath, request.Scope, request.RepoFilter);
        progress.Step($"Executing mutants for {repositories.Count} repositor(y/ies) " +
                      $"({_options.MaxParallelism} repos in parallel, {_options.StrykerConcurrency} test runners each)");

        return await ParallelRepos.RunAsync(repositories, _options.MaxParallelism, async (repo, cancellationToken) =>
        {
            var repoResult = store.Load(repo);
            var worktreePath = Path.Combine(layout.RepoDirectory(repo.Slug), "worktree");

            if (!Directory.Exists(worktreePath))
            {
                progress.Warn($"{repo.RelativePath}: no worktree found — run instrument first");
            }

            foreach (var project in repo.Projects.Where(p => p.Kind == ProjectKind.DotNet))
            {
                // Resume: skip a project whose mutation result was already recorded.
                if (request.Resume &&
                    repoResult.Projects.FirstOrDefault(p => p.Path == project.Path && p.Kind == project.Kind)?.Mutation is not null)
                {
                    progress.Info($"{repo.RelativePath} / {project.Name}: mutants already executed — skipping (resume)");
                    continue;
                }

                progress.Step($"{repo.RelativePath} / {project.Name}");
                var effectiveWorktree = Directory.Exists(worktreePath) ? worktreePath : repo.Path;

                // Use the baseline to decide which suites are sound to mutate with.
                var existing = repoResult.Projects.FirstOrDefault(p => p.Path == project.Path && p.Kind == project.Kind);
                var suites = existing?.Baseline?.Suites ?? [];
                var greenNames = suites.Count > 0
                    ? suites.Where(s => s.IsMutationCandidate).Select(s => s.Name).ToHashSet(StringComparer.OrdinalIgnoreCase)
                    : null; // no per-suite data → let Stryker use whatever it finds
                var excludedSuites = suites.Where(s => !s.IsMutationCandidate).ToList();

                var mutation = await RunMutationsAsync(
                    effectiveWorktree, layout, repo.Slug, greenNames, excludedSuites, progress, cancellationToken);

                repoResult = store.Upsert(repoResult, project, p => p with { Mutation = mutation });
            }

            store.Save(repoResult);

            // Results have been collected into the output folder; the worktree is no longer
            // needed. Remove it (and prune git's bookkeeping) unless the user opted to keep it.
            if (Directory.Exists(worktreePath) && !_options.KeepWorktrees)
            {
                await worktreeManager.RemoveAsync(repo.Path, worktreePath, progress, cancellationToken);
                progress.Info($"  Cleaned up worktree for {repo.RelativePath}");
            }

            return repoResult;
        }, cancellationToken);
    }

    private async Task<MutationResult> RunMutationsAsync(
        string worktreePath,
        OutputLayout layout,
        string slug,
        IReadOnlySet<string>? greenNames,
        IReadOnlyList<TestSuiteResult> excludedSuites,
        IProgressReporter progress,
        CancellationToken cancellationToken)
    {
        // Preflight: if the repo can't even restore (private feed unreachable/unauthorized), skip the
        // expensive Stryker run and flag it up front rather than burning the full process timeout.
        if (_options.RestorePreflight)
        {
            var (ok, why) = await strykerRunner.RestorePreflightAsync(worktreePath, progress, cancellationToken);
            if (!ok)
            {
                progress.Warn($"  Skipping mutation — dotnet restore failed: {why}");
                return new MutationResult
                {
                    Kind = ProjectKind.DotNet,
                    Status = StageStatus.Skipped,
                    ExcludedSuites = excludedSuites,
                    Message = $"Skipped: dotnet restore failed before mutation: {why}",
                };
            }
        }

        var plan = StrykerRunner.PlanRun(worktreePath, greenNames);

        if (excludedSuites.Count > 0)
        {
            progress.Warn($"  Excluding {excludedSuites.Count} suite(s) with failing baselines from mutation: " +
                          string.Join(", ", excludedSuites.Select(s => s.Name)));
        }

        if (plan.SourceProjects.Count == 0)
        {
            return new MutationResult
            {
                Kind = ProjectKind.DotNet,
                Status = StageStatus.Failed,
                UsedSuites = plan.GreenTestProjects.Select(Path.GetFileNameWithoutExtension).ToList()!,
                ExcludedSuites = excludedSuites,
                Message = "No green test suites/source projects available to mutate.",
            };
        }

        progress.Info($"  Mutating {plan.SourceProjects.Count} source project(s) with " +
                      $"{plan.GreenTestProjects.Count} green suite(s)");

        var perProject = new List<SourceMutationResult>();
        var aggregate = new MutationCounts();
        double totalSeconds = 0;
        string? representativeReport = null;

        foreach (var source in plan.SourceProjects)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var sourceName = Path.GetFileNameWithoutExtension(source);
            var run = await strykerRunner.RunMutationAsync(plan, source, worktreePath, progress, cancellationToken);
            totalSeconds += run.Duration.TotalSeconds;

            if (run.MutationReportPath is null || !File.Exists(run.MutationReportPath))
            {
                progress.Error($"    {sourceName}: no mutation report ({Tail(run.Output)})");
                perProject.Add(new SourceMutationResult
                {
                    ProjectName = sourceName,
                    Status = StageStatus.Failed,
                    Message = "Stryker produced no mutation-report.json.",
                });
                continue;
            }

            var collected = Path.Combine(layout.StrykerDirectory(slug), $"mutation-report.{sourceName}.json");
            Directory.CreateDirectory(Path.GetDirectoryName(collected)!);
            File.Copy(run.MutationReportPath, collected, overwrite: true);
            representativeReport ??= collected;

            var counts = reportParser.Parse(collected);
            aggregate = Add(aggregate, counts);
            progress.Success($"    {sourceName}: {counts.Score}% (killed {counts.Killed}, survived {counts.Survived})");

            perProject.Add(new SourceMutationResult
            {
                ProjectName = sourceName,
                Status = StageStatus.Succeeded,
                Counts = counts,
                ReportFile = Path.Combine("stryker", Path.GetFileName(collected)),
            });
        }

        var anySucceeded = perProject.Any(p => p.Status == StageStatus.Succeeded);
        progress.Success($"  Aggregate mutation score {aggregate.Score}% across {perProject.Count} project(s)");

        return new MutationResult
        {
            Kind = ProjectKind.DotNet,
            Status = anySucceeded ? StageStatus.Succeeded : StageStatus.Failed,
            Counts = aggregate,
            Projects = perProject,
            UsedSuites = plan.GreenTestProjects.Select(Path.GetFileNameWithoutExtension).ToList()!,
            ExcludedSuites = excludedSuites,
            DurationSeconds = Math.Round(totalSeconds, 1),
            ReportFile = representativeReport is not null
                ? Path.Combine("stryker", Path.GetFileName(representativeReport))
                : null,
        };
    }

    private static MutationCounts Add(MutationCounts a, MutationCounts b) => new()
    {
        Killed = a.Killed + b.Killed,
        Survived = a.Survived + b.Survived,
        Timeout = a.Timeout + b.Timeout,
        NoCoverage = a.NoCoverage + b.NoCoverage,
        CompileErrors = a.CompileErrors + b.CompileErrors,
        Ignored = a.Ignored + b.Ignored,
    };

    private static string Tail(string text, int lines = 6)
    {
        var split = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        return string.Join(" ", split.TakeLast(lines)).Trim();
    }
}
