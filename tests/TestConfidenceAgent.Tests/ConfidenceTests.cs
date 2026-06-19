using TestConfidenceAgent.Core.Discovery;
using TestConfidenceAgent.Core.Reporting;
using TestConfidenceAgent.Core.Reporting.Models;

namespace TestConfidenceAgent.Tests;

public sealed class ConfidenceCalculatorTests
{
    private static ProjectResult Project(
        int total, int passed, double? coverage, MutationCounts? mutation, params TestSuiteResult[] suites) =>
        new()
        {
            Name = "P", Kind = ProjectKind.DotNet, Path = "/p.sln",
            Baseline = new BaselineResult
            {
                Kind = ProjectKind.DotNet, Framework = TestFramework.DotNet, Status = StageStatus.Succeeded,
                TotalTests = total, PassedTests = passed, Suites = suites,
                Coverage = coverage is null ? null : new CoverageResult { LinePercent = coverage.Value, LinesCovered = (int)coverage, LinesValid = 100 },
            },
            Mutation = mutation is null ? null : new MutationResult
            {
                Kind = ProjectKind.DotNet, Status = StageStatus.Succeeded, Counts = mutation,
            },
        };

    [Fact]
    public void Blends_signals_with_documented_weights()
    {
        // mutation 80 (8killed/2survived), coverage 80, passRate 100, suite inclusion 100 (1/1)
        var p = Project(10, 10, 80, new MutationCounts { Killed = 8, Survived = 2 },
            new TestSuiteResult { Name = "Unit", Status = StageStatus.Succeeded, TotalTests = 10, PassedTests = 10 });

        var score = ConfidenceCalculator.ForProject(p);

        // 0.5*80 + 0.2*80 + 0.15*100 + 0.15*100 = 40+16+15+15 = 86
        Assert.Equal(86, score.Overall);
        Assert.Equal("B", score.Grade);
        Assert.Equal(4, score.Components.Count);
    }

    [Fact]
    public void Renormalises_when_signals_missing()
    {
        // Only mutation present → score equals the mutation score.
        var p = Project(0, 0, null, new MutationCounts { Killed = 6, Survived = 4 });
        var score = ConfidenceCalculator.ForProject(p);
        Assert.Equal(60, score.Overall);
        Assert.Single(score.Components);
    }

    [Fact]
    public void Flags_suites_excluded_due_to_failing_baseline()
    {
        var p = Project(20, 18, 50, new MutationCounts { Killed = 5, Survived = 5 },
            new TestSuiteResult { Name = "Unit", Status = StageStatus.Succeeded, TotalTests = 10, PassedTests = 10 },
            new TestSuiteResult
            {
                Name = "Integration", Status = StageStatus.Failed, TotalTests = 10, PassedTests = 8, FailedTests = 2,
                ExclusionReason = "baseline failing (2 failed) — excluded from mutation",
            });

        var score = ConfidenceCalculator.ForProject(p);

        var flag = Assert.Single(score.Flags);
        Assert.Contains("Integration", flag);
        Assert.Contains("excluded from mutation", flag);
        // Suite inclusion is 1/2 = 50.
        Assert.Contains(score.Components, c => c.Name == "Suite inclusion" && c.Value == 50);
    }
}

public sealed class CoberturaParserTests
{
    [Fact]
    public void Aggregates_line_coverage_across_files()
    {
        var dir = TestFactory.NewTempDir();
        var a = Path.Combine(dir, "a.cobertura.xml");
        var b = Path.Combine(dir, "b.cobertura.xml");
        File.WriteAllText(a, "<coverage lines-covered=\"30\" lines-valid=\"60\" branch-rate=\"0.5\"></coverage>");
        File.WriteAllText(b, "<coverage lines-covered=\"40\" lines-valid=\"40\" branch-rate=\"1.0\"></coverage>");

        var coverage = CoberturaParser.ParseMany([a, b]);

        Assert.NotNull(coverage);
        Assert.Equal(70, coverage!.LinesCovered);
        Assert.Equal(100, coverage.LinesValid);
        Assert.Equal(70, coverage.LinePercent); // 70/100
    }
}
