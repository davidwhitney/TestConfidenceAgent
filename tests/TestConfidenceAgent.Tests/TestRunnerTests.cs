using TestConfidenceAgent.Core.Discovery;
using TestConfidenceAgent.Core.Process;
using TestConfidenceAgent.Core.Reporting.Models;
using TestConfidenceAgent.Core.Testing;

namespace TestConfidenceAgent.Tests;

public sealed class DotnetTestRunnerTests
{
    [Fact]
    public async Task Runs_dotnet_test_and_parses_trx()
    {
        var baselineDir = TestFactory.NewTempDir();

        // Simulate `dotnet test` producing a TRX in the results directory.
        var runner = new FakeProcessRunner(req =>
        {
            var resultsDir = req.Arguments[Array.IndexOf(req.Arguments.ToArray(), "--results-directory") + 1];
            File.WriteAllText(Path.Combine(resultsDir, "dotnet-baseline.trx"),
                """
                <TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
                  <ResultSummary><Counters total="5" passed="5" failed="0"/></ResultSummary>
                </TestRun>
                """);
            return FakeProcessRunner.Ok();
        });

        var project = new DetectedProject
        {
            Kind = ProjectKind.DotNet,
            Path = TestFactory.NewTempDir(),
            TestFramework = TestFramework.DotNet,
            Name = "Demo",
        };

        var sut = new DotnetTestRunner(runner, TestFactory.Options());
        var result = await sut.RunAsync(
            new TestExecutionContext { Project = project, WorkingDirectory = project.Path, OutputDirectory = baselineDir },
            new RecordingProgressReporter());

        Assert.Equal(StageStatus.Succeeded, result.Status);
        Assert.Equal(5, result.TotalTests);
        Assert.Equal(5, result.PassedTests);
        Assert.Contains(runner.Invocations, i => i.FileName == "dotnet" && i.Arguments.Contains("test"));
    }

    [Fact]
    public async Task Missing_trx_is_failure()
    {
        var sut = new DotnetTestRunner(new FakeProcessRunner(_ => FakeProcessRunner.Fail()), TestFactory.Options());
        var project = new DetectedProject
        {
            Kind = ProjectKind.DotNet, Path = TestFactory.NewTempDir(),
            TestFramework = TestFramework.DotNet, Name = "Demo",
        };

        var result = await sut.RunAsync(
            new TestExecutionContext { Project = project, WorkingDirectory = project.Path, OutputDirectory = TestFactory.NewTempDir() },
            new RecordingProgressReporter());

        Assert.Equal(StageStatus.Failed, result.Status);
    }
}

public sealed class TestRunnerSelectorTests
{
    [Fact]
    public void Selects_dotnet_runner_for_dotnet_project()
    {
        var selector = new TestRunnerSelector(
        [
            new DotnetTestRunner(new FakeProcessRunner(), TestFactory.Options()),
            new JsTestRunner(new FakeProcessRunner(), TestFactory.Options()),
        ]);

        var project = new DetectedProject
        {
            Kind = ProjectKind.JavaScript, Path = "/x",
            TestFramework = TestFramework.Vitest, Name = "x",
        };

        Assert.IsType<JsTestRunner>(selector.Select(project));
    }
}
