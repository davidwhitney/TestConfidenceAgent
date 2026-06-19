using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TestConfidenceAgent;
using TestConfidenceAgent.Core.Commands;
using TestConfidenceAgent.Core.Process;
using TestConfidenceAgent.Core.Reporting;
using TestConfidenceAgent.Core.Reporting.Models;

namespace TestConfidenceAgent.ComponentTests;

public sealed class PipelineComponentTests
{
    private static ServiceProvider BuildServices(out SimulatedToolchainProcessRunner runner)
    {
        runner = new SimulatedToolchainProcessRunner();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection([]).Build();

        var services = new ServiceCollection();
        services.AddTestConfidenceAgent(configuration);
        // Replace the real process runner with the simulated toolchain (last registration wins).
        services.AddSingleton<IProcessRunner>(runner);
        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task Full_evaluate_pipeline_produces_reports_and_html()
    {
        var root = Fixtures.NewTempDir();
        var output = Fixtures.NewTempDir();
        Fixtures.CreateDotNetRepo(root, "Demo");

        var sp = BuildServices(out var runner);
        var evaluate = sp.GetRequiredService<EvaluateCommand>();

        var result = await evaluate.ExecuteAsync(new EvaluateRequest
        {
            RootPath = root,
            OutputPath = output,
        }, new NullProgressReporter());

        // 1. Index written.
        Assert.True(File.Exists(Path.Combine(output, "index.json")));

        // 2. Per-repo result has baseline + mutation.
        var layout = new OutputLayout(output);
        var repoResult = layout.ReadJson<RepoResult>(layout.RepoResultFile("Demo"));
        Assert.NotNull(repoResult);
        var project = Assert.Single(repoResult!.Projects);
        Assert.Equal(StageStatus.Succeeded, project.Baseline!.Status);
        Assert.Equal(7, project.Baseline.TotalTests);
        Assert.Equal(StageStatus.Succeeded, project.Mutation!.Status);
        Assert.Equal(75, project.Mutation.Counts.Score); // 3 killed / 4 valid

        // 3. Instrumentation succeeded (fully deterministic).
        Assert.Equal(StageStatus.Succeeded, project.Instrumentation!.Status);

        // 4. HTML report rendered with the score.
        Assert.True(File.Exists(result.ReportPath));
        var html = File.ReadAllText(result.ReportPath);
        Assert.Contains("75%", html);
        Assert.Contains("Demo", html);

        // 5. The toolchain was actually driven (dotnet test, stryker).
        Assert.Contains(runner.Invocations, i => i.FileName == "dotnet" && i.Arguments.Contains("test"));
        Assert.Contains(runner.Invocations, i => i.FileName == "dotnet" && i.Arguments.Contains("stryker"));

        // 6. By default no git worktree is used — instrumentation runs in place on the checkout —
        //    so no worktree is ever created or left polluting the disk.
        Assert.DoesNotContain(runner.Invocations, i => i.FileName == "git" && i.Arguments.Contains("worktree"));
        Assert.False(Directory.Exists(Path.Combine(output, "repos", "Demo", "worktree")));
        Assert.True(project.Instrumentation!.InPlace);
    }

    [Fact]
    public async Task Worktree_mode_isolates_and_cleans_up_when_enabled()
    {
        var root = Fixtures.NewTempDir();
        var output = Fixtures.NewTempDir();
        Fixtures.CreateDotNetRepo(root, "Demo");

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["TestConfidenceAgent:UseWorktree"] = "true",
        }).Build();
        var runner = new SimulatedToolchainProcessRunner();
        var services = new ServiceCollection();
        services.AddTestConfidenceAgent(configuration);
        services.AddSingleton<IProcessRunner>(runner);
        var sp = services.BuildServiceProvider();

        var result = await sp.GetRequiredService<EvaluateCommand>().ExecuteAsync(
            new EvaluateRequest { RootPath = root, OutputPath = output }, new NullProgressReporter());

        // With the worktree opted in: it is created, then removed afterwards.
        Assert.Contains(runner.Invocations, i => i.FileName == "git" && i.Arguments.Contains("worktree"));
        Assert.Contains(runner.Invocations, i => i.FileName == "git" && i.Arguments.Contains("remove"));
        Assert.False(Directory.Exists(Path.Combine(output, "repos", "Demo", "worktree")));
        Assert.Equal(75, result.MutationScore);
    }

    [Fact]
    public async Task Evaluates_multiple_repositories_in_parallel()
    {
        var root = Fixtures.NewTempDir();
        var output = Fixtures.NewTempDir();
        foreach (var name in new[] { "Alpha", "Bravo", "Charlie" })
        {
            Fixtures.CreateDotNetRepo(root, name);
        }

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["TestConfidenceAgent:MaxParallelism"] = "3",
        }).Build();
        var runner = new SimulatedToolchainProcessRunner();
        var services = new ServiceCollection();
        services.AddTestConfidenceAgent(configuration);
        services.AddSingleton<IProcessRunner>(runner);
        var sp = services.BuildServiceProvider();

        var result = await sp.GetRequiredService<EvaluateCommand>().ExecuteAsync(
            new EvaluateRequest { RootPath = root, OutputPath = output }, new NullProgressReporter());

        // All three repos must produce results (verifies thread-safe aggregation + per-repo isolation).
        Assert.Equal(3, result.RepositoryCount);
        var layout = new OutputLayout(output);
        foreach (var name in new[] { "Alpha", "Bravo", "Charlie" })
        {
            var repoResult = layout.ReadJson<RepoResult>(layout.RepoResultFile(name));
            Assert.NotNull(repoResult);
            Assert.Equal(StageStatus.Succeeded, Assert.Single(repoResult!.Projects).Mutation!.Status);
        }
    }

    [Fact]
    public async Task Report_only_rerenders_without_running_tools()
    {
        var root = Fixtures.NewTempDir();
        var output = Fixtures.NewTempDir();
        Fixtures.CreateDotNetRepo(root, "Demo");

        var sp = BuildServices(out _);
        var evaluate = sp.GetRequiredService<EvaluateCommand>();

        // First, a full run to populate output.
        await evaluate.ExecuteAsync(new EvaluateRequest { RootPath = root, OutputPath = output }, new NullProgressReporter());
        var reportPath = Path.Combine(output, "report", "index.html");
        File.Delete(reportPath);

        // Now report-only: regenerate purely from existing output, with a fresh container/runner.
        var sp2 = BuildServices(out var runner2);
        var evaluate2 = sp2.GetRequiredService<EvaluateCommand>();
        var result = await evaluate2.ExecuteAsync(
            new EvaluateRequest { RootPath = root, OutputPath = output, ReportOnly = true }, new NullProgressReporter());

        Assert.True(File.Exists(result.ReportPath));
        Assert.Equal(75, result.MutationScore);
        // Report-only must not invoke any external tools.
        Assert.Empty(runner2.Invocations);
    }

    [Fact]
    public async Task Resume_skips_already_completed_work()
    {
        var root = Fixtures.NewTempDir();
        var output = Fixtures.NewTempDir();
        Fixtures.CreateDotNetRepo(root, "Demo");

        // First full run populates baseline + instrumentation + mutation.
        var sp1 = BuildServices(out _);
        await sp1.GetRequiredService<EvaluateCommand>().ExecuteAsync(
            new EvaluateRequest { RootPath = root, OutputPath = output }, new NullProgressReporter());

        // Resume run: everything is already done, so no toolchain process should be invoked.
        var sp2 = BuildServices(out var runner2);
        var result = await sp2.GetRequiredService<EvaluateCommand>().ExecuteAsync(
            new EvaluateRequest { RootPath = root, OutputPath = output, Resume = true }, new NullProgressReporter());

        Assert.Empty(runner2.Invocations); // nothing re-run
        Assert.Equal(75, result.MutationScore); // result preserved/rerendered
    }

    [Fact]
    public async Task Glob_scope_narrows_repositories()
    {
        var root = Fixtures.NewTempDir();
        var output = Fixtures.NewTempDir();
        Fixtures.CreateDotNetRepo(Path.Combine(root, "team-a"), "Svc1");
        Fixtures.CreateDotNetRepo(Path.Combine(root, "team-b"), "Svc2");

        var sp = BuildServices(out _);
        var index = sp.GetRequiredService<RepositoryIndexCommand>();

        var result = await index.ExecuteAsync(new RepositoryIndexRequest
        {
            RootPath = root,
            OutputPath = output,
            Scope = new TestConfidenceAgent.Core.Discovery.GlobScope(["team-a/**"], []),
        }, new NullProgressReporter());

        var entry = Assert.Single(result.Repositories);
        Assert.Equal("team-a/Svc1", entry.RelativePath);
    }
}
