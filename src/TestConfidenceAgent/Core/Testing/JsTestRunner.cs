using TestConfidenceAgent.Core.Abstractions;
using TestConfidenceAgent.Core.Configuration;
using TestConfidenceAgent.Core.Discovery;
using TestConfidenceAgent.Core.Process;
using TestConfidenceAgent.Core.Reporting;
using TestConfidenceAgent.Core.Reporting.Models;
using Microsoft.Extensions.Options;

namespace TestConfidenceAgent.Core.Testing;

/// <summary>
/// Runs Vitest or Jest baseline tests via <c>npx</c>, emitting their JSON report
/// which is parsed for baseline counts. A single runner handles both because the
/// JSON shapes are compatible; only the invocation differs.
/// </summary>
public sealed class JsTestRunner(IProcessRunner processRunner, IOptions<AgentOptions> options) : ITestRunner
{
    private readonly AgentOptions _options = options.Value;

    public bool CanRun(DetectedProject project) =>
        project.Kind == ProjectKind.JavaScript &&
        project.TestFramework is TestFramework.Vitest or TestFramework.Jest;

    public async Task<BaselineResult> RunAsync(
        TestExecutionContext context,
        IProgressReporter progress,
        CancellationToken cancellationToken = default)
    {
        var project = context.Project;
        var baselineOutputDir = context.OutputDirectory;
        Directory.CreateDirectory(baselineOutputDir);
        var cwd = context.ResolveWorkingDirectory();

        var (reportName, args) = project.TestFramework switch
        {
            TestFramework.Vitest => ("vitest-baseline.json", new List<string>
            {
                "vitest", "run", "--reporter=json",
                $"--outputFile={Path.Combine(baselineOutputDir, "vitest-baseline.json")}",
            }),
            _ => ("jest-baseline.json", new List<string>
            {
                "jest", "--ci", "--json",
                $"--outputFile={Path.Combine(baselineOutputDir, "jest-baseline.json")}",
            }),
        };

        progress.Info($"npx {string.Join(' ', args)} → {project.Name}");

        var result = await processRunner.RunAsync(
            new ProcessRequest
            {
                FileName = "npx",
                Arguments = args,
                WorkingDirectory = cwd,
                Timeout = _options.ProcessTimeout,
            },
            line => progress.Info(line),
            cancellationToken);

        var reportPath = Path.Combine(baselineOutputDir, reportName);
        TestCounts? counts = File.Exists(reportPath) ? JsTestReportParser.Parse(reportPath) : null;
        var status = counts is not null ? StageStatus.Succeeded : StageStatus.Failed;

        return new BaselineResult
        {
            Kind = ProjectKind.JavaScript,
            Framework = project.TestFramework,
            Status = status,
            TotalTests = counts?.Total ?? 0,
            PassedTests = counts?.Passed ?? 0,
            FailedTests = counts?.Failed ?? 0,
            SkippedTests = counts?.Skipped ?? 0,
            DurationSeconds = Math.Round(result.Duration.TotalSeconds, 1),
            ReportFile = File.Exists(reportPath) ? Path.Combine("baseline", reportName) : null,
            Message = counts is null ? $"No JSON report produced (exit {result.ExitCode})." : null,
        };
    }
}
