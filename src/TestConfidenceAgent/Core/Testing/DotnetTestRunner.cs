using TestConfidenceAgent.Core.Abstractions;
using TestConfidenceAgent.Core.Configuration;
using TestConfidenceAgent.Core.Discovery;
using TestConfidenceAgent.Core.Process;
using TestConfidenceAgent.Core.Reporting;
using TestConfidenceAgent.Core.Reporting.Models;
using Microsoft.Extensions.Options;

namespace TestConfidenceAgent.Core.Testing;

/// <summary>
/// Runs the baseline .NET tests. When a repository has multiple test projects each is run
/// individually (with code coverage) so the tool knows which suites are green — green
/// suites drive the mutation run and red ones are flagged as excluded. Falls back to a
/// single solution run when no test projects are discovered.
/// </summary>
public sealed class DotnetTestRunner(IProcessRunner processRunner, IOptions<AgentOptions> options) : ITestRunner
{
    private readonly AgentOptions _options = options.Value;

    public bool CanRun(DetectedProject project) => project.Kind == ProjectKind.DotNet;

    public async Task<BaselineResult> RunAsync(
        TestExecutionContext context,
        IProgressReporter progress,
        CancellationToken cancellationToken = default)
    {
        var baselineOutputDir = context.OutputDirectory;
        Directory.CreateDirectory(baselineOutputDir);

        var repoDirectory = context.ResolveWorkingDirectory();

        var testProjects = ProjectInspector.EnumerateCsproj(repoDirectory)
            .Where(ProjectInspector.IsTestProject)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return testProjects.Count == 0
            ? await RunWholeAsync(context.Project, repoDirectory, baselineOutputDir, progress, cancellationToken)
            : await RunPerSuiteAsync(testProjects, repoDirectory, baselineOutputDir, progress, cancellationToken);
    }

    private async Task<BaselineResult> RunPerSuiteAsync(
        IReadOnlyList<string> testProjects,
        string repoDirectory,
        string baselineOutputDir,
        IProgressReporter progress,
        CancellationToken cancellationToken)
    {
        var suites = new List<TestSuiteResult>();
        var coberturaFiles = new List<string>();
        var startedAt = DateTimeOffset.UtcNow;
        string? firstReport = null;
        var coverletProjects = 0;

        // Restore local dotnet tools first: some repos generate code at build time via tools
        // declared in a tool manifest (OpenAPI/AsyncAPI clients, etc.), and a fresh worktree
        // won't build without them. Best-effort — harmless when there is no manifest.
        await TryRestoreToolsAsync(repoDirectory, progress, cancellationToken);

        foreach (var testProject in testProjects)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = Path.GetFileNameWithoutExtension(testProject);
            var suiteDir = Path.Combine(baselineOutputDir, name);
            Directory.CreateDirectory(suiteDir);

            // Build this test project (and only its dependency closure) explicitly first, then run
            // with --no-build. Building per test project avoids two failure modes on a fresh
            // worktree: a whole-solution build failing on unrelated projects, and `dotnet test`'s
            // own implicit builds racing over shared source projects (CS0006 "metadata file not found").
            var built = await TryBuildProjectAsync(testProject, repoDirectory, progress, cancellationToken);

            // Only collect coverage when the suite actually references coverlet.collector,
            // otherwise --collect produces nothing and just slows the run down.
            var collectCoverage = ProjectInspector.ReferencesCoverletCollector(testProject);
            if (collectCoverage) coverletProjects++;

            var args = new List<string>
            {
                "test", testProject,
                "--logger", "trx",
                "--results-directory", suiteDir,
                "--nologo",
            };
            if (built)
            {
                args.Add("--no-build");
            }
            if (collectCoverage)
            {
                args.Add("--collect:XPlat Code Coverage");
            }

            progress.Info($"dotnet test → {name}{(collectCoverage ? " (+coverage)" : "")}");
            var result = await processRunner.RunAsync(new ProcessRequest
            {
                FileName = "dotnet",
                Arguments = args,
                WorkingDirectory = repoDirectory,
                Timeout = _options.ProcessTimeout,
            }, line => progress.Info(line), cancellationToken);

            var counts = AggregateTrx(suiteDir);
            coberturaFiles.AddRange(Directory.EnumerateFiles(suiteDir, "coverage.cobertura.xml", SearchOption.AllDirectories));

            var status = counts is null ? StageStatus.Failed
                : counts.Failed > 0 ? StageStatus.Failed
                : StageStatus.Succeeded;

            var suite = new TestSuiteResult
            {
                Name = name,
                Status = status,
                TotalTests = counts?.Total ?? 0,
                PassedTests = counts?.Passed ?? 0,
                FailedTests = counts?.Failed ?? 0,
                SkippedTests = counts?.Skipped ?? 0,
                ExclusionReason = status == StageStatus.Succeeded ? null
                    : counts is null ? $"no test results produced (exit {result.ExitCode})"
                    : $"baseline failing ({counts.Failed} failed) — excluded from mutation",
            };
            suites.Add(suite);

            if (status == StageStatus.Succeeded) progress.Success($"  {name}: {suite.PassedTests}/{suite.TotalTests} passed");
            else progress.Warn($"  {name}: {suite.ExclusionReason}");

            firstReport ??= Directory.EnumerateFiles(suiteDir, "*.trx").FirstOrDefault();
        }

        var total = Sum(suites, s => s.TotalTests);
        var coverage = CoberturaParser.ParseMany(coberturaFiles);

        string? coverageNote = null;
        if (coverage is null)
        {
            coverageNote = coverletProjects == 0
                ? "not collected — no test project references coverlet.collector"
                : "coverlet.collector is referenced but no coverage report was produced";
        }

        return new BaselineResult
        {
            Kind = ProjectKind.DotNet,
            Framework = TestFramework.DotNet,
            Status = suites.Any(s => s.Status == StageStatus.Succeeded) ? StageStatus.Succeeded : StageStatus.Failed,
            TotalTests = total,
            PassedTests = Sum(suites, s => s.PassedTests),
            FailedTests = Sum(suites, s => s.FailedTests),
            SkippedTests = Sum(suites, s => s.SkippedTests),
            Suites = suites,
            Coverage = coverage,
            CoverageNote = coverageNote,
            DurationSeconds = Math.Round((DateTimeOffset.UtcNow - startedAt).TotalSeconds, 1),
            ReportFile = firstReport is not null
                ? Path.Combine("baseline", Path.GetRelativePath(baselineOutputDir, firstReport))
                : null,
            Message = $"{suites.Count(s => s.Status == StageStatus.Succeeded)}/{suites.Count} suites green",
        };
    }

    private async Task<BaselineResult> RunWholeAsync(
        DetectedProject project,
        string repoDirectory,
        string baselineOutputDir,
        IProgressReporter progress,
        CancellationToken cancellationToken)
    {
        // No discrete test projects found: run `dotnet test` in the working directory so it
        // discovers whatever solution/project lives there (works for both repo and worktree).
        var args = new List<string> { "test", "--logger", "trx", "--results-directory", baselineOutputDir, "--nologo" };

        progress.Info($"dotnet test → {project.Name}");
        var result = await processRunner.RunAsync(new ProcessRequest
        {
            FileName = "dotnet",
            Arguments = args,
            WorkingDirectory = repoDirectory,
            Timeout = _options.ProcessTimeout,
        }, line => progress.Info(line), cancellationToken);

        var counts = AggregateTrx(baselineOutputDir);
        var trxFiles = Directory.Exists(baselineOutputDir) ? Directory.GetFiles(baselineOutputDir, "*.trx") : [];

        // No TRX + a clean exit means there were simply no tests to run (a tool/library repo) —
        // that's "skipped: no tests", not a failure. A non-zero exit with no TRX is a real build/run error.
        var status = counts is not null ? StageStatus.Succeeded
            : result.ExitCode == 0 ? StageStatus.Skipped
            : StageStatus.Failed;

        return new BaselineResult
        {
            Kind = ProjectKind.DotNet,
            Framework = TestFramework.DotNet,
            Status = status,
            TotalTests = counts?.Total ?? 0,
            PassedTests = counts?.Passed ?? 0,
            FailedTests = counts?.Failed ?? 0,
            SkippedTests = counts?.Skipped ?? 0,
            DurationSeconds = Math.Round(result.Duration.TotalSeconds, 1),
            ReportFile = trxFiles.Length > 0 ? Path.Combine("baseline", Path.GetFileName(trxFiles[0])) : null,
            Message = counts is not null ? null
                : status == StageStatus.Skipped ? "No test projects / no tests found."
                : $"No TRX produced (exit {result.ExitCode}). {Tail(result.CombinedOutput)}",
        };
    }

    /// <summary>
    /// Build a single test project (and its dependency closure) so it can then be tested with
    /// --no-build. Returns true on success; on failure the caller lets `dotnet test` attempt its
    /// own build so the real error still surfaces in the suite result.
    /// </summary>
    private async Task TryRestoreToolsAsync(string repoDirectory, IProgressReporter progress, CancellationToken ct)
    {
        var hasManifest = File.Exists(Path.Combine(repoDirectory, ".config", "dotnet-tools.json"))
            || File.Exists(Path.Combine(repoDirectory, "dotnet-tools.json"));
        if (!hasManifest)
        {
            return;
        }

        progress.Info("dotnet tool restore (for build-time code generators)");
        await processRunner.RunAsync(new ProcessRequest
        {
            FileName = "dotnet",
            Arguments = ["tool", "restore"],
            WorkingDirectory = repoDirectory,
            Timeout = _options.ProcessTimeout,
        }, line => progress.Info(line), ct);
    }

    private async Task<bool> TryBuildProjectAsync(string testProject, string repoDirectory, IProgressReporter progress, CancellationToken ct)
    {
        var result = await processRunner.RunAsync(new ProcessRequest
        {
            FileName = "dotnet",
            Arguments = ["build", testProject, "--nologo"],
            WorkingDirectory = repoDirectory,
            Timeout = _options.ProcessTimeout,
        }, line => progress.Info(line), ct);

        return result.Success;
    }

    private static TestCounts? AggregateTrx(string directory)
    {
        if (!Directory.Exists(directory)) return null;
        TestCounts? counts = null;
        foreach (var trx in Directory.GetFiles(directory, "*.trx"))
        {
            var parsed = TrxParser.Parse(trx);
            counts = counts is null ? parsed : new TestCounts(
                counts.Total + parsed.Total, counts.Passed + parsed.Passed,
                counts.Failed + parsed.Failed, counts.Skipped + parsed.Skipped);
        }
        return counts;
    }

    private static int Sum(IEnumerable<TestSuiteResult> suites, Func<TestSuiteResult, int> selector) =>
        suites.Sum(selector);

    private static string Tail(string text, int lines = 8)
    {
        var split = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        return string.Join(" ", split.TakeLast(lines)).Trim();
    }
}
