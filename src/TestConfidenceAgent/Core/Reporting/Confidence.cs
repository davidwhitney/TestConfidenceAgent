using TestConfidenceAgent.Core.Reporting.Models;

namespace TestConfidenceAgent.Core.Reporting;

/// <summary>A single signal shown in the confidence breakdown.</summary>
public sealed record ConfidenceComponent(string Name, double Value, string Detail);

/// <summary>
/// A "test confidence" rating (0–100 + letter grade). Confidence is <b>coverage-gated</b>:
/// the headline is <c>mutation score × line coverage</c> — the share of the codebase that is
/// both exercised by tests <i>and</i> resistant to mutation. A suite that kills every mutant
/// on a tiny covered sliver therefore cannot earn a good grade, and a project whose coverage
/// was never measured is left explicitly unrated rather than scored leniently.
/// </summary>
public sealed record ConfidenceScore
{
    public required double Overall { get; init; }
    public required string Grade { get; init; }
    public required IReadOnlyList<ConfidenceComponent> Components { get; init; }
    public required IReadOnlyList<string> Flags { get; init; }

    /// <summary>True when a numeric grade could be computed (both mutation and coverage present).</summary>
    public bool IsRated => Grade is not ("N/A" or "Unrated");
}

/// <summary>
/// Computes <see cref="ConfidenceScore"/> from a project's results. The score is
/// <c>mutationScore% × lineCoverage% ÷ 100</c> — so low coverage drags the grade down hard
/// regardless of how well the covered code is tested. Without coverage data the project is
/// marked <c>Unrated</c>; failing/excluded suites are surfaced as flags.
/// </summary>
public static class ConfidenceCalculator
{
    public static ConfidenceScore ForProject(ProjectResult project)
    {
        var components = new List<ConfidenceComponent>();
        var flags = new List<string>();

        var baseline = project.Baseline;
        var mutation = project.Mutation;

        double? mutationScore = mutation is { Status: StageStatus.Succeeded } && mutation.Counts.Valid > 0
            ? mutation.Counts.Score
            : null;
        double? coverage = baseline?.Coverage?.LinePercent;

        if (mutationScore is not null)
        {
            components.Add(new ConfidenceComponent("Mutation score", mutationScore.Value,
                $"{mutation!.Counts.Detected}/{mutation.Counts.Valid} mutants detected"));
        }
        if (coverage is not null)
        {
            var c = baseline!.Coverage!;
            components.Add(new ConfidenceComponent("Line coverage", coverage.Value, $"{c.LinesCovered}/{c.LinesValid} lines"));
        }

        // Context signals (not part of the score, but shown and flagged).
        if (baseline is not null && baseline.TotalTests > 0)
        {
            var passRate = (double)baseline.PassedTests / baseline.TotalTests * 100;
            components.Add(new ConfidenceComponent("Test pass rate", passRate,
                $"{baseline.PassedTests}/{baseline.TotalTests} passing"));
        }

        var suites = baseline?.Suites ?? [];
        foreach (var excluded in suites.Where(s => !s.IsMutationCandidate))
        {
            flags.Add($"Excluded '{excluded.Name}': {excluded.ExclusionReason ?? "baseline not green"}");
        }
        if (suites.Count == 0 && mutation?.ExcludedSuites is { Count: > 0 } ex)
        {
            foreach (var excluded in ex)
            {
                flags.Add($"Excluded '{excluded.Name}': {excluded.ExclusionReason ?? "baseline not green"}");
            }
        }

        // Coverage-gated confidence: the proportion of the codebase that is both covered and mutation-resistant.
        if (mutationScore is null)
        {
            return new ConfidenceScore { Overall = 0, Grade = "N/A", Components = components, Flags = flags };
        }
        if (coverage is null)
        {
            flags.Insert(0, "Coverage not measured — confidence can't be rated (run with coverage enabled).");
            return new ConfidenceScore { Overall = 0, Grade = "Unrated", Components = components, Flags = flags };
        }

        var effective = Math.Round(mutationScore.Value * coverage.Value / 100.0, 1);
        components.Add(new ConfidenceComponent("Effective coverage", effective,
            $"{mutationScore.Value}% mutation × {coverage.Value}% coverage"));

        return new ConfidenceScore
        {
            Overall = effective,
            Grade = GradeFor(effective),
            Components = components,
            Flags = flags,
        };
    }

    /// <summary>Aggregate across many projects — averages only the rated ones (those with coverage).</summary>
    public static ConfidenceScore ForProjects(IEnumerable<ProjectResult> projects)
    {
        var scores = projects.Select(ForProject).ToList();
        var rated = scores.Where(s => s.IsRated).ToList();
        var flags = scores.SelectMany(s => s.Flags).Distinct().ToList();

        if (rated.Count == 0)
        {
            return new ConfidenceScore { Overall = 0, Grade = "Unrated", Components = [], Flags = flags };
        }

        var overall = Math.Round(rated.Average(s => s.Overall), 1);
        return new ConfidenceScore { Overall = overall, Grade = GradeFor(overall), Components = [], Flags = flags };
    }

    // Bands for "effective coverage" (mutation × coverage). Demanding by design: an A means most of
    // the codebase is both covered and mutation-resistant; a tiny well-tested sliver cannot reach it.
    public static string GradeFor(double score) => score switch
    {
        >= 80 => "A",   // e.g. ~90% coverage × ~90% mutation
        >= 60 => "B",   // e.g. ~85% × ~70%
        >= 40 => "C",   // e.g. ~70% × ~57%
        >= 25 => "D",
        _ => "F",
    };
}
