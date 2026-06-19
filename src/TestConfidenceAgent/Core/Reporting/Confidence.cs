using TestConfidenceAgent.Core.Reporting.Models;

namespace TestConfidenceAgent.Core.Reporting;

/// <summary>A single weighted component contributing to the confidence score.</summary>
public sealed record ConfidenceComponent(string Name, double Value, double Weight, string Detail);

/// <summary>
/// A composite "test confidence" rating (0–100 + letter grade) that blends the signals
/// the tool collects: how strong the tests are at catching bugs (mutation score), how
/// much code they touch (coverage), how many pass, and how much had to be excluded from
/// the mutation run because of failing/infra-bound suites.
/// </summary>
public sealed record ConfidenceScore
{
    public required double Overall { get; init; }
    public required string Grade { get; init; }
    public required IReadOnlyList<ConfidenceComponent> Components { get; init; }
    public required IReadOnlyList<string> Flags { get; init; }
}

/// <summary>
/// Computes <see cref="ConfidenceScore"/> from a project's collected results. Weights are
/// transparent and surfaced in the report. Components with no data are dropped and the
/// remaining weights are renormalised, so a project without coverage still scores fairly.
/// </summary>
public static class ConfidenceCalculator
{
    // Mutation score is the strongest signal of test effectiveness, so it dominates.
    private const double MutationWeight = 0.50;
    private const double CoverageWeight = 0.20;
    private const double PassRateWeight = 0.15;
    private const double SuiteInclusionWeight = 0.15;

    public static ConfidenceScore ForProject(ProjectResult project)
    {
        var components = new List<ConfidenceComponent>();
        var flags = new List<string>();

        var baseline = project.Baseline;
        var mutation = project.Mutation;

        // 1. Mutation score (effectiveness).
        if (mutation is { Status: StageStatus.Succeeded } && mutation.Counts.Valid > 0)
        {
            components.Add(new ConfidenceComponent(
                "Mutation score", mutation.Counts.Score, MutationWeight,
                $"{mutation.Counts.Detected}/{mutation.Counts.Valid} mutants detected"));
        }

        // 2. Raw coverage (reach).
        if (baseline?.Coverage is { } cov)
        {
            components.Add(new ConfidenceComponent(
                "Line coverage", cov.LinePercent, CoverageWeight,
                $"{cov.LinesCovered}/{cov.LinesValid} lines"));
        }

        // 3. Test pass rate (health).
        if (baseline is not null && baseline.TotalTests > 0)
        {
            var passRate = (double)baseline.PassedTests / baseline.TotalTests * 100;
            components.Add(new ConfidenceComponent(
                "Test pass rate", passRate, PassRateWeight,
                $"{baseline.PassedTests}/{baseline.TotalTests} passing"));
        }

        // 4. Suite inclusion (how much we could actually mutate vs. what was excluded).
        var suites = baseline?.Suites ?? [];
        if (suites.Count > 0)
        {
            var included = suites.Count(s => s.IsMutationCandidate);
            var inclusion = (double)included / suites.Count * 100;
            components.Add(new ConfidenceComponent(
                "Suite inclusion", inclusion, SuiteInclusionWeight,
                $"{included}/{suites.Count} suites usable for mutation"));

            foreach (var excluded in suites.Where(s => !s.IsMutationCandidate))
            {
                flags.Add($"Excluded '{excluded.Name}': {excluded.ExclusionReason ?? "baseline not green"}");
            }
        }

        if (mutation?.ExcludedSuites is { Count: > 0 } && suites.Count == 0)
        {
            foreach (var excluded in mutation.ExcludedSuites)
            {
                flags.Add($"Excluded '{excluded.Name}': {excluded.ExclusionReason ?? "baseline not green"}");
            }
        }

        return Build(components, flags);
    }

    /// <summary>Aggregate score across many projects (e.g. a whole run), weighting each equally.</summary>
    public static ConfidenceScore ForProjects(IEnumerable<ProjectResult> projects)
    {
        var scores = projects.Select(ForProject).Where(s => s.Components.Count > 0).ToList();
        if (scores.Count == 0)
        {
            return new ConfidenceScore { Overall = 0, Grade = "N/A", Components = [], Flags = [] };
        }

        var overall = Math.Round(scores.Average(s => s.Overall), 1);
        var flags = scores.SelectMany(s => s.Flags).Distinct().ToList();
        return new ConfidenceScore
        {
            Overall = overall,
            Grade = GradeFor(overall),
            Components = [],
            Flags = flags,
        };
    }

    private static ConfidenceScore Build(List<ConfidenceComponent> components, List<string> flags)
    {
        if (components.Count == 0)
        {
            return new ConfidenceScore { Overall = 0, Grade = "N/A", Components = components, Flags = flags };
        }

        var totalWeight = components.Sum(c => c.Weight);
        var overall = Math.Round(components.Sum(c => c.Value * c.Weight) / totalWeight, 1);

        return new ConfidenceScore
        {
            Overall = overall,
            Grade = GradeFor(overall),
            Components = components,
            Flags = flags,
        };
    }

    public static string GradeFor(double score) => score switch
    {
        >= 90 => "A",
        >= 80 => "B",
        >= 70 => "C",
        >= 60 => "D",
        _ => "F",
    };
}
