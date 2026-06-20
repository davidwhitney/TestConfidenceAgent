using TestConfidenceAgent.Core.Discovery;
using TestConfidenceAgent.Core.Reporting;
using TestConfidenceAgent.Core.Reporting.Models;
using TestConfidenceAgent.Core.Stryker;

namespace TestConfidenceAgent.Tests;

public sealed class StrykerRunnerTests
{
    [Fact]
    public async Task Scaffold_creates_manifest_installs_tool_and_writes_config()
    {
        var worktree = TestFactory.NewTempDir();
        var runner = new FakeProcessRunner(req =>
        {
            // Simulate `dotnet new tool-manifest` creating the manifest file.
            if (req.Arguments.Contains("tool-manifest"))
            {
                var manifest = Path.Combine(req.WorkingDirectory, ".config", "dotnet-tools.json");
                Directory.CreateDirectory(Path.GetDirectoryName(manifest)!);
                File.WriteAllText(manifest, "{\"tools\":{}}");
            }
            return FakeProcessRunner.Ok();
        });

        var sut = new StrykerRunner(runner, TestFactory.Options());
        var result = await sut.ScaffoldDotNetAsync(worktree, new RecordingProgressReporter());

        Assert.True(result.Success);
        Assert.True(File.Exists(Path.Combine(worktree, "stryker-config.json")));
        var config = File.ReadAllText(Path.Combine(worktree, "stryker-config.json"));
        Assert.Contains("stryker-config", config);
        Assert.Contains("json", config);
        Assert.Contains(runner.Invocations, i => i.Arguments.Contains("install") && i.Arguments.Contains("dotnet-stryker"));
    }

    [Fact]
    public async Task Scaffold_updates_stryker_when_an_old_version_is_already_pinned()
    {
        var worktree = TestFactory.NewTempDir();
        // Pre-create a manifest that already pins an (old) dotnet-stryker.
        var manifestDir = Path.Combine(worktree, ".config");
        Directory.CreateDirectory(manifestDir);
        File.WriteAllText(Path.Combine(manifestDir, "dotnet-tools.json"),
            "{\"version\":1,\"tools\":{\"dotnet-stryker\":{\"version\":\"3.9.2\",\"commands\":[\"dotnet-stryker\"]}}}");

        var runner = new FakeProcessRunner();
        var sut = new StrykerRunner(runner, TestFactory.Options());
        var result = await sut.ScaffoldDotNetAsync(worktree, new RecordingProgressReporter());

        Assert.True(result.Success);
        // It must update (not skip) the pinned old version so it works on the current SDK.
        Assert.Contains(runner.Invocations, i => i.Arguments.Contains("update") && i.Arguments.Contains("dotnet-stryker"));
        Assert.DoesNotContain(runner.Invocations, i => i.Arguments.Contains("install") && i.Arguments.Contains("dotnet-stryker"));
    }

    [Fact]
    public void Locates_latest_mutation_report()
    {
        var worktree = TestFactory.NewTempDir();
        var reportDir = Path.Combine(worktree, "StrykerOutput", "2026-01-01", "reports");
        Directory.CreateDirectory(reportDir);
        var report = Path.Combine(reportDir, "mutation-report.json");
        File.WriteAllText(report, "{}");

        Assert.Equal(report, StrykerRunner.LocateMutationReport(worktree));
    }

    [Fact]
    public void Rejects_stale_report_from_an_earlier_run()
    {
        // A report left by a previous source project's run must NOT be collected by a later run
        // that produced none — otherwise multi-source repos duplicate one project's score.
        var worktree = TestFactory.NewTempDir();
        var dir = Path.Combine(worktree, "ProjA.Tests", "StrykerOutput", "2026-01-01", "reports");
        Directory.CreateDirectory(dir);
        var stale = Path.Combine(dir, "mutation-report.json");
        File.WriteAllText(stale, "{}");
        File.SetLastWriteTimeUtc(stale, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        // With a notBefore after the stale report's timestamp, nothing qualifies.
        Assert.Null(StrykerRunner.LocateMutationReport(worktree, new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc)));
        // Without the guard the old behaviour (newest wins) still finds it.
        Assert.Equal(stale, StrykerRunner.LocateMutationReport(worktree));
    }

    [Fact]
    public void Scopes_report_to_the_run_working_directory()
    {
        // Two source projects mutate in the same checkout; each report must be found under its own
        // working directory, not whichever happens to be newest across the whole tree.
        var worktree = TestFactory.NewTempDir();
        string Report(string proj)
        {
            var d = Path.Combine(worktree, proj, "StrykerOutput", "2026-01-01", "reports");
            Directory.CreateDirectory(d);
            var p = Path.Combine(d, "mutation-report.json");
            File.WriteAllText(p, $"{{\"proj\":\"{proj}\"}}");
            return p;
        }
        var a = Report("ProjA.Tests");
        var b = Report("ProjB.Tests");

        Assert.Equal(a, StrykerRunner.LocateMutationReport(Path.Combine(worktree, "ProjA.Tests")));
        Assert.Equal(b, StrykerRunner.LocateMutationReport(Path.Combine(worktree, "ProjB.Tests")));
    }
}

public sealed class RepoResultStoreTests
{
    [Fact]
    public void Upsert_merges_stage_data_for_same_project()
    {
        var output = TestFactory.NewTempDir();
        var layout = new OutputLayout(output);
        var store = new RepoResultStore(layout);

        var repo = new DiscoveredRepository
        {
            Path = "/r", RelativePath = "r", Slug = "r",
            Projects = [new DetectedProject { Kind = ProjectKind.DotNet, Path = "/r/x.sln", Name = "x", TestFramework = TestFramework.DotNet }],
        };
        var project = repo.Projects[0];

        var result = store.Load(repo);
        result = store.Upsert(result, project, p => p with { Baseline = new BaselineResult { Kind = ProjectKind.DotNet, Framework = TestFramework.DotNet, Status = StageStatus.Succeeded, TotalTests = 3 } });
        result = store.Upsert(result, project, p => p with { Mutation = new MutationResult { Kind = ProjectKind.DotNet, Status = StageStatus.Succeeded } });

        var merged = Assert.Single(result.Projects);
        Assert.NotNull(merged.Baseline);
        Assert.NotNull(merged.Mutation);
        Assert.Equal(3, merged.Baseline!.TotalTests);
    }
}

public sealed class ReportAggregatorTests
{
    [Fact]
    public void Excludes_javascript_projects_and_dotnet_less_repos()
    {
        var output = TestFactory.NewTempDir();
        var layout = new OutputLayout(output);

        // A .NET repo with a JS project mixed in.
        layout.WriteJson(layout.RepoResultFile("dotnet"), new RepoResult
        {
            Slug = "dotnet", RelativePath = "dotnet", RepoPath = "/d",
            Projects =
            [
                new ProjectResult { Name = "App.sln", Kind = ProjectKind.DotNet, Path = "/d/App.sln" },
                new ProjectResult { Name = "web", Kind = ProjectKind.JavaScript, Path = "/d/web" },
            ],
        });
        // A JS-only repo.
        layout.WriteJson(layout.RepoResultFile("jsonly"), new RepoResult
        {
            Slug = "jsonly", RelativePath = "jsonly", RepoPath = "/j",
            Projects = [new ProjectResult { Name = "web", Kind = ProjectKind.JavaScript, Path = "/j/web" }],
        });

        var report = new ReportAggregator().Aggregate(output);

        var repo = Assert.Single(report.Repositories);      // jsonly dropped entirely
        Assert.Equal("dotnet", repo.Slug);
        var project = Assert.Single(repo.Projects);          // JS project dropped
        Assert.Equal(ProjectKind.DotNet, project.Kind);
    }
}

public sealed class HtmlReportRendererTests
{
    [Fact]
    public void Renders_summary_and_scores()
    {
        var report = new RunReport
        {
            Manifest = new RunManifest { RootPath = "/r", OutputPath = "/o", StartedUtc = "now", RepositoryCount = 1 },
            Repositories =
            [
                new RepoResult
                {
                    Slug = "r", RelativePath = "r", RepoPath = "/r",
                    Projects =
                    [
                        new ProjectResult
                        {
                            Name = "x", Kind = ProjectKind.DotNet, Path = "/r/x.sln",
                            Baseline = new BaselineResult { Kind = ProjectKind.DotNet, Framework = TestFramework.DotNet, Status = StageStatus.Succeeded, TotalTests = 4, PassedTests = 4 },
                            Mutation = new MutationResult { Kind = ProjectKind.DotNet, Status = StageStatus.Succeeded, Counts = new MutationCounts { Killed = 8, Survived = 2 } },
                        },
                    ],
                },
            ],
        };

        var html = new HtmlReportRenderer().Render(report);

        Assert.Contains("TestConfidenceAgent", html);
        Assert.Contains("80%", html); // 8 killed / 10 valid
        Assert.Contains("4/4 passing", html); // confidence pass-rate component detail
        Assert.Contains("Confidence", html);
    }
}
