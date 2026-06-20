using Microsoft.Extensions.Options;
using TestConfidenceAgent.Core.Abstractions;
using TestConfidenceAgent.Core.Configuration;
using TestConfidenceAgent.Core.Discovery;
using TestConfidenceAgent.Core.Process;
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
    IProcessRunner processRunner,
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

            var ranMutation = false;
            foreach (var project in repo.Projects.Where(p => p.Kind == ProjectKind.DotNet))
            {
                // Resume: skip a project whose mutation result was already recorded.
                if (request.Resume &&
                    repoResult.Projects.FirstOrDefault(p => p.Path == project.Path && p.Kind == project.Kind)?.Mutation is not null)
                {
                    progress.Info($"{repo.RelativePath} / {project.Name}: mutants already executed — skipping (resume)");
                    continue;
                }

                ranMutation = true;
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
            // artifacts are no longer needed. Tidy up unless the user opted to keep them — but
            // only when we actually ran mutation this invocation (a fully-resumed repo was already
            // cleaned up by the run that produced it, so re-cleaning would needlessly touch git).
            if (!_options.KeepWorktrees && ranMutation)
            {
                if (Directory.Exists(worktreePath))
                {
                    await worktreeManager.RemoveAsync(repo.Path, worktreePath, progress, cancellationToken);
                    progress.Info($"  Cleaned up worktree for {repo.RelativePath}");
                }
                else
                {
                    await CleanUpInPlaceAsync(repo, repoResult, progress, cancellationToken);
                }
            }

            return repoResult;
        }, cancellationToken);
    }

    /// <summary>
    /// Undo the in-place scaffolding so the developer's checkout is left exactly as we found it.
    /// For files we <b>edited</b> (a pre-existing tool manifest, coverlet-injected test projects)
    /// we restore the original via <c>git checkout</c> when the file is tracked — exact bytes,
    /// no XML reformatting — falling back to a surgical revert/delete for untracked files. Files
    /// we <b>created</b> are deleted, along with any StrykerOutput folder. All best-effort: we
    /// only touch artifacts we recorded, never the developer's other work.
    /// </summary>
    private async Task CleanUpInPlaceAsync(
        DiscoveredRepository repo, RepoResult repoResult, IProgressReporter progress, CancellationToken ct)
    {
        var instrumentations = repoResult.Projects
            .Select(p => p.Instrumentation)
            .Where(i => i is { InPlace: true })
            .ToList();
        if (instrumentations.Count == 0)
        {
            return;
        }

        // Restore edited files. Prefer `git checkout` (restores exact original bytes for tracked
        // files); for anything not tracked, fall back to the surgical coverlet revert.
        var revertFiles = instrumentations.SelectMany(i => i!.RevertProjectFiles).Distinct().ToList();
        var untracked = new List<string>();
        foreach (var file in revertFiles)
        {
            if (!await TryGitRestoreAsync(repo.Path, file, ct))
            {
                untracked.Add(file);
            }
        }
        if (untracked.Count > 0)
        {
            coverletInjector.Revert(untracked);
        }

        // Delete the files we created (they did not exist before, so deletion restores the tree).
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

    /// <summary>
    /// Restore a file to its committed state with <c>git checkout -- &lt;file&gt;</c>. Returns false
    /// if the file isn't tracked (so the caller can fall back), true if git restored it. Skips the
    /// restore when the file already matches HEAD, to avoid clobbering nothing.
    /// </summary>
    private async Task<bool> TryGitRestoreAsync(string repoPath, string file, CancellationToken ct)
    {
        try
        {
            var tracked = await processRunner.RunAsync(new ProcessRequest
            {
                FileName = "git",
                Arguments = ["ls-files", "--error-unmatch", file],
                WorkingDirectory = repoPath,
                Timeout = TimeSpan.FromSeconds(30),
            }, _ => { }, ct);
            if (!tracked.Success)
            {
                return false; // not tracked — caller handles it
            }

            var restore = await processRunner.RunAsync(new ProcessRequest
            {
                FileName = "git",
                Arguments = ["checkout", "--", file],
                WorkingDirectory = repoPath,
                Timeout = TimeSpan.FromSeconds(30),
            }, _ => { }, ct);
            return restore.Success;
        }
        catch
        {
            return false;
        }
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

        progress.Info($"  Mutating {plan.Targets.Count} source project(s) with " +
                      $"{plan.GreenTestProjects.Count} green suite(s)");

        var perProject = new List<SourceMutationResult>();
        var aggregate = new MutationCounts();
        double totalSeconds = 0;
        string? representativeReport = null;

        foreach (var target in plan.Targets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var sourceName = Path.GetFileNameWithoutExtension(target.SourceProject);
            var run = await strykerRunner.RunMutationAsync(target, worktreePath, progress, cancellationToken);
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

            var strykerDir = layout.StrykerDirectory(slug);
            Directory.CreateDirectory(strykerDir);

            var collected = Path.Combine(strykerDir, $"mutation-report.{sourceName}.json");
            File.Copy(run.MutationReportPath, collected, overwrite: true);
            representativeReport ??= collected;

            // Collect the browsable HTML report too, so the per-mutant detail is preserved as
            // context even after the worktree / in-place StrykerOutput is cleaned up.
            string? htmlRelative = null;
            if (run.MutationHtmlReportPath is not null && File.Exists(run.MutationHtmlReportPath))
            {
                var collectedHtml = Path.Combine(strykerDir, $"mutation-report.{sourceName}.html");
                File.Copy(run.MutationHtmlReportPath, collectedHtml, overwrite: true);
                htmlRelative = Path.Combine("stryker", Path.GetFileName(collectedHtml));
            }

            var counts = reportParser.Parse(collected);
            aggregate = Add(aggregate, counts);
            progress.Success($"    {sourceName}: {counts.Score}% (killed {counts.Killed}, survived {counts.Survived})");

            perProject.Add(new SourceMutationResult
            {
                ProjectName = sourceName,
                Status = StageStatus.Succeeded,
                Counts = counts,
                ReportFile = Path.Combine("stryker", Path.GetFileName(collected)),
                HtmlReportFile = htmlRelative,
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
