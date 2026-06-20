using TestConfidenceAgent.Core.Discovery;

namespace TestConfidenceAgent.Core.Reporting.Models;

/// <summary>Outcome status shared by the various stages.</summary>
public enum StageStatus
{
    Pending,
    Succeeded,
    Failed,
    Skipped,
}

/// <summary>The baseline outcome of a single test project (suite) within a repository.</summary>
public sealed record TestSuiteResult
{
    public required string Name { get; init; }
    public required StageStatus Status { get; init; }
    public int TotalTests { get; init; }
    public int PassedTests { get; init; }
    public int FailedTests { get; init; }
    public int SkippedTests { get; init; }

    /// <summary>True when this suite is a sound basis for mutation testing (green baseline).</summary>
    public bool IsMutationCandidate => Status == StageStatus.Succeeded && FailedTests == 0;

    /// <summary>If excluded from the mutation run, the human-readable reason.</summary>
    public string? ExclusionReason { get; init; }
}

/// <summary>Raw code-coverage figures collected during the baseline run (from coverlet/cobertura).</summary>
public sealed record CoverageResult
{
    public double LinePercent { get; init; }
    public double BranchPercent { get; init; }
    public int LinesCovered { get; init; }
    public int LinesValid { get; init; }
}

/// <summary>Result of the baseline test run for a single project.</summary>
public sealed record BaselineResult
{
    public required ProjectKind Kind { get; init; }
    public required TestFramework Framework { get; init; }
    public required StageStatus Status { get; init; }
    public int TotalTests { get; init; }
    public int PassedTests { get; init; }
    public int FailedTests { get; init; }
    public int SkippedTests { get; init; }
    public double DurationSeconds { get; init; }

    /// <summary>Per-test-project baseline results, when the repo has multiple test projects.</summary>
    public IReadOnlyList<TestSuiteResult> Suites { get; init; } = [];

    /// <summary>Raw code coverage collected during the baseline, when available.</summary>
    public CoverageResult? Coverage { get; init; }

    /// <summary>When coverage is absent, why (e.g. no test project references coverlet.collector).</summary>
    public string? CoverageNote { get; init; }

    /// <summary>Relative path (within the repo's output folder) to the raw report file collected.</summary>
    public string? ReportFile { get; init; }

    public string? Message { get; init; }
}

/// <summary>A single mutant's roll-up category, mirroring Stryker's mutation states.</summary>
public sealed record MutationCounts
{
    public int Killed { get; init; }
    public int Survived { get; init; }
    public int Timeout { get; init; }
    public int NoCoverage { get; init; }
    public int CompileErrors { get; init; }
    public int Ignored { get; init; }

    /// <summary>Total mutants that count toward the score (killed + survived + timeout + no-coverage).</summary>
    public int Detected => Killed + Timeout;

    public int Valid => Killed + Survived + Timeout + NoCoverage;

    /// <summary>Mutation score percentage: detected / valid * 100.</summary>
    public double Score => Valid == 0 ? 0 : Math.Round((double)Detected / Valid * 100, 2);
}

/// <summary>The mutation outcome for a single mutated source project.</summary>
public sealed record SourceMutationResult
{
    public required string ProjectName { get; init; }
    public required StageStatus Status { get; init; }
    public MutationCounts Counts { get; init; } = new();

    /// <summary>Collected machine-readable per-mutant report (mutation-report.&lt;project&gt;.json).</summary>
    public string? ReportFile { get; init; }

    /// <summary>Collected browsable HTML report (mutation-report.&lt;project&gt;.html), when Stryker produced one.</summary>
    public string? HtmlReportFile { get; init; }

    public string? Message { get; init; }
}

/// <summary>Result of the mutation test run for a repository (aggregated across mutated projects).</summary>
public sealed record MutationResult
{
    public required ProjectKind Kind { get; init; }
    public required StageStatus Status { get; init; }

    /// <summary>Aggregate mutation counts across all mutated source projects.</summary>
    public MutationCounts Counts { get; init; } = new();
    public double DurationSeconds { get; init; }

    /// <summary>Per-source-project mutation breakdown.</summary>
    public IReadOnlyList<SourceMutationResult> Projects { get; init; } = [];

    /// <summary>Test suites used to drive the mutation run (green baseline).</summary>
    public IReadOnlyList<string> UsedSuites { get; init; } = [];

    /// <summary>Suites excluded from the run because their baseline was not green, with reasons.</summary>
    public IReadOnlyList<TestSuiteResult> ExcludedSuites { get; init; } = [];

    /// <summary>Relative path (within the repo output folder) to a representative mutation-report.json.</summary>
    public string? ReportFile { get; init; }

    public string? Message { get; init; }
}

/// <summary>Records the deterministic instrumentation actions taken for a project.</summary>
public sealed record InstrumentationResult
{
    public required StageStatus Status { get; init; }

    /// <summary>True when a worktree was created for the instrumentation.</summary>
    public bool WorktreeCreated { get; init; }

    /// <summary>
    /// True when instrumentation ran in place on the repository checkout (no worktree). In this
    /// mode the scaffolding edits the real repo, so <see cref="CleanupFiles"/> and
    /// <see cref="RevertProjectFiles"/> are removed/reverted after the mutation pass.
    /// </summary>
    public bool InPlace { get; init; }

    /// <summary>Absolute path to the working directory used (worktree, or the repo when in place).</summary>
    public string? WorktreePath { get; init; }

    /// <summary>
    /// Files the scaffolding created (tool manifest, stryker-config.json). Deleted on cleanup in
    /// in-place mode — they were generated by us, so removing them restores the checkout.
    /// </summary>
    public IReadOnlyList<string> CleanupFiles { get; init; } = [];

    /// <summary>
    /// Project/props files we edited to inject coverlet.collector. On cleanup the injected
    /// reference is removed (only the element we added), leaving the rest of the file untouched.
    /// </summary>
    public IReadOnlyList<string> RevertProjectFiles { get; init; } = [];

    /// <summary>Deterministic steps performed (tool manifest, config generation, etc.).</summary>
    public IReadOnlyList<string> DeterministicSteps { get; init; } = [];

    public string? Message { get; init; }
}

/// <summary>The complete per-repository result, persisted as repo-result.json.</summary>
public sealed record RepoResult
{
    public required string Slug { get; init; }
    public required string RelativePath { get; init; }
    public required string RepoPath { get; init; }
    public IReadOnlyList<ProjectResult> Projects { get; init; } = [];
    public string? Message { get; init; }
}

/// <summary>Per-project roll-up of all stages.</summary>
public sealed record ProjectResult
{
    public required string Name { get; init; }
    public required ProjectKind Kind { get; init; }
    public required string Path { get; init; }
    public BaselineResult? Baseline { get; init; }
    public InstrumentationResult? Instrumentation { get; init; }
    public MutationResult? Mutation { get; init; }
}

/// <summary>Top-level manifest describing a run.</summary>
public sealed record RunManifest
{
    public required string RootPath { get; init; }
    public required string OutputPath { get; init; }
    public required string StartedUtc { get; init; }
    public string? CompletedUtc { get; init; }
    public int RepositoryCount { get; init; }
}
