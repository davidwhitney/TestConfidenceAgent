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
    public void Confidence_is_mutation_score_times_coverage()
    {
        // mutation 80 (8 killed / 2 survived) × coverage 80% = 64
        var p = Project(10, 10, 80, new MutationCounts { Killed = 8, Survived = 2 },
            new TestSuiteResult { Name = "Unit", Status = StageStatus.Succeeded, TotalTests = 10, PassedTests = 10 });

        var score = ConfidenceCalculator.ForProject(p);

        Assert.Equal(64, score.Overall);
        Assert.Equal("B", score.Grade);
        Assert.True(score.IsRated);
    }

    [Fact]
    public void Low_coverage_caps_the_grade_even_with_perfect_mutation()
    {
        // 100% mutation on a 10%-covered sliver → only 10% effective → grade F.
        var p = Project(5, 5, 10, new MutationCounts { Killed = 10, Survived = 0 });
        var score = ConfidenceCalculator.ForProject(p);

        Assert.Equal(10, score.Overall);
        Assert.Equal("F", score.Grade);
    }

    [Fact]
    public void No_coverage_data_means_unrated()
    {
        var p = Project(10, 10, coverage: null, new MutationCounts { Killed = 9, Survived = 1 });
        var score = ConfidenceCalculator.ForProject(p);

        Assert.False(score.IsRated);
        Assert.Equal("Unrated", score.Grade);
        Assert.Contains(score.Flags, f => f.Contains("Coverage not measured"));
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

        Assert.Equal(25, score.Overall); // 50% mutation × 50% coverage
        var flag = Assert.Single(score.Flags);
        Assert.Contains("Integration", flag);
        Assert.Contains("excluded from mutation", flag);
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
