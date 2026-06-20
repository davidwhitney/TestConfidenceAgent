using Microsoft.Extensions.Options;
using TestConfidenceAgent.Core.Abstractions;
using TestConfidenceAgent.Core.Configuration;
using TestConfidenceAgent.Core.Discovery;
using TestConfidenceAgent.Core.Reporting;
using TestConfidenceAgent.Core.Reporting.Models;
using TestConfidenceAgent.Core.Stryker;
using TestConfidenceAgent.Core.Testing;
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
    CoverletInjector coverletInjector,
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

            if (_options.UseWorktree && !Directory.Exists(worktreePath))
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

            // Results have been collected into the output folder, so the instrumentation
            // artifacts are no longer needed. Tidy up unless the user opted to keep them.
            if (!_options.KeepWorktrees)
            {
                if (Directory.Exists(worktreePath))
                {
                    await worktreeManager.RemoveAsync(repo.Path, worktreePath, progress, cancellationToken);
                    progress.Info($"  Cleaned up worktree for {repo.RelativePath}");
                }
                else
                {
                    CleanUpInPlace(repo, repoResult, progress);
                }
            }

            return repoResult;
        }, cancellationToken);
    }

    /// <summary>
    /// Undo the in-place scaffolding so the developer's checkout is left as we found it: revert
    /// the injected coverlet references, delete the files we created (tool manifest, stryker
    /// config), and remove every StrykerOutput folder Stryker left behind. All best-effort — we
    /// only touch artifacts we recorded creating, never the user's own files.
    /// </summary>
    private void CleanUpInPlace(DiscoveredRepository repo, RepoResult repoResult, IProgressReporter progress)
    {
        var instrumentations = repoResult.Projects
            .Select(p => p.Instrumentation)
            .Where(i => i is { InPlace: true })
            .ToList();
        if (instrumentations.Count == 0)
        {
            return;
        }

        // Revert injected coverlet.collector references (surgically removes only what we added).
        var revertFiles = instrumentations.SelectMany(i => i!.RevertProjectFiles).Distinct().ToList();
        if (revertFiles.Count > 0)
        {
            coverletInjector.Revert(revertFiles);
        }

        // Delete the scaffolding files we created.
        foreach (var file in instrumentations.SelectMany(i => i!.CleanupFiles).Distinct())
        {
            TryDeleteFile(file);
        }

        // Remove an empty .config directory left by a tool manifest we created.
        var configDir = Path.Combine(repo.Path, ".config");
        if (Directory.Exists(configDir) && !Directory.EnumerateFileSystemEntries(configDir).Any())
        {
            TryDeleteDirectory(configDir);
        }

        // Remove Stryker's working/output folders from the checkout.
        foreach (var strykerOutput in SafeEnumerateDirectories(repo.Path, "StrykerOutput"))
        {
            TryDeleteDirectory(strykerOutput);
        }

        progress.Info($"  Cleaned up in-place instrumentation for {repo.RelativePath}");
    }

    private static IEnumerable<string> SafeEnumerateDirectories(string root, string name)
    {
        try
        {
            return Directory.EnumerateDirectories(root, name, SearchOption.AllDirectories).ToList();
        }
        catch
        {
            return [];
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch { /* best-effort */ }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
        catch { /* best-effort */ }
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
        // Cheap pre-check first (file enumeration only): if there are no green test suites and so
        // no source projects to mutate, mutation can't possibly produce a report. Skip it up front —
        // before the dotnet restore preflight and any Stryker work — and record it as Skipped (not
        // Failed): there is simply nothing to mutate, which is not a failure of the suite.
        var plan = StrykerRunner.PlanRun(worktreePath, greenNames);

        if (excludedSuites.Count > 0)
        {
            progress.Warn($"  Excluding {excludedSuites.Count} suite(s) with failing baselines from mutation: " +
                          string.Join(", ", excludedSuites.Select(s => s.Name)));
        }

        if (plan.SourceProjects.Count == 0)
        {
            var reason = excludedSuites.Count > 0
                ? "no green test suites (all baselines red/excluded) — nothing to mutate"
                : "no tests / no green test suites to mutate";
            progress.Info($"  Skipping mutation — {reason}");
            return new MutationResult
            {
                Kind = ProjectKind.DotNet,
                Status = StageStatus.Skipped,
                ExcludedSuites = excludedSuites,
                Message = $"Skipped: {reason}.",
            };
        }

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
