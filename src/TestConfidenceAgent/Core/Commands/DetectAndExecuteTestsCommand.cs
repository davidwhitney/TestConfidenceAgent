using Microsoft.Extensions.Options;
using TestConfidenceAgent.Core.Abstractions;
using TestConfidenceAgent.Core.Configuration;
using TestConfidenceAgent.Core.Discovery;
using TestConfidenceAgent.Core.Reporting;
using TestConfidenceAgent.Core.Reporting.Models;
using TestConfidenceAgent.Core.Testing;

namespace TestConfidenceAgent.Core.Commands;

/// <summary>
/// Detects the test framework for every project in scope and runs it to collect a
/// baseline test report, persisting results under each repository's output folder.
/// Repositories are processed in parallel; detection and invocation are deterministic.
/// </summary>
public sealed class DetectAndExecuteTestsCommand(
    RepositoryLocator locator, TestRunnerSelector runnerSelector, IOptions<AgentOptions> options) : ICommand<DetectAndExecuteTestsRequest, IReadOnlyList<RepoResult>>
{
    private readonly AgentOptions _options = options.Value;

    public async Task<IReadOnlyList<RepoResult>> ExecuteAsync(
        DetectAndExecuteTestsRequest request,
        IProgressReporter progress,
        CancellationToken cancellationToken = default)
    {
        var layout = new OutputLayout(request.OutputPath);
        layout.EnsureRoot();
        var store = new RepoResultStore(layout);

        var repositories = locator.Resolve(request.RootPath, request.Scope, request.RepoFilter);
        progress.Step($"Running baseline tests for {repositories.Count} repositor(y/ies) " +
                      $"({_options.MaxParallelism} in parallel)");

        return await ParallelRepos.RunAsync(repositories, _options.MaxParallelism, async (repo, ct) =>
        {
            layout.EnsureRepoDirectories(repo.Slug);
            var repoResult = store.Load(repo);

            if (!repo.HasInstrumentableProjects)
            {
                progress.Warn($"{repo.RelativePath}: no instrumentable projects, skipping");
                store.Save(repoResult);
                return repoResult;
            }

            progress.Step($"{repo.RelativePath}");

            // The baseline runs on the real working tree: it reflects the developer's actual
            // tests (including uncommitted/generated files a fresh worktree would be missing).
            var workingDirectory = repo.Path;

            foreach (var project in repo.Projects)
            {
                // Resume: skip a project whose baseline was already recorded in a previous run.
                if (request.Resume &&
                    repoResult.Projects.FirstOrDefault(p => p.Path == project.Path && p.Kind == project.Kind)?.Baseline is not null)
                {
                    progress.Info($"  {repo.RelativePath}/{project.Name}: baseline already done — skipping (resume)");
                    continue;
                }

                var runner = runnerSelector.Select(project);
                if (runner is null)
                {
                    progress.Warn($"  {project.Name}: no test runner for {project.Kind}/{project.TestFramework}");
                    repoResult = store.Upsert(repoResult, project, p => p with
                    {
                        Baseline = new BaselineResult
                        {
                            Kind = project.Kind,
                            Framework = project.TestFramework,
                            Status = StageStatus.Skipped,
                            Message = "No matching test runner.",
                        },
                    });
                    continue;
                }

                var baseline = await runner.RunAsync(new TestExecutionContext
                {
                    Project = project,
                    WorkingDirectory = workingDirectory,
                    OutputDirectory = layout.BaselineDirectory(repo.Slug),
                }, progress, ct);

                if (baseline.Status == StageStatus.Succeeded)
                {
                    progress.Success($"  {repo.RelativePath}/{project.Name}: {baseline.PassedTests}/{baseline.TotalTests} passed");
                }
                else
                {
                    progress.Error($"  {repo.RelativePath}/{project.Name}: baseline failed — {baseline.Message}");
                }

                repoResult = store.Upsert(repoResult, project, p => p with { Baseline = baseline });
            }

            store.Save(repoResult);
            return repoResult;
        }, cancellationToken);
    }
}
