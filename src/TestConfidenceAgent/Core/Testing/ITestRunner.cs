using TestConfidenceAgent.Core.Abstractions;
using TestConfidenceAgent.Core.Discovery;
using TestConfidenceAgent.Core.Reporting.Models;

namespace TestConfidenceAgent.Core.Testing;

/// <summary>
/// Everything a test runner needs for one baseline execution. Bundles the detected
/// project (identity + framework), the directory tests should actually run in (the
/// worktree when instrumented, otherwise the repository), and where to write reports —
/// so runner APIs take one cohesive value instead of a list of loose primitives.
/// </summary>
public sealed record TestExecutionContext
{
    /// <summary>The project to test (its path identifies the result; framework selects the runner).</summary>
    public required DetectedProject Project { get; init; }

    /// <summary>Directory to execute tests in: the worktree when present, else the repository.</summary>
    public required string WorkingDirectory { get; init; }

    /// <summary>Directory to write the collected raw test reports into.</summary>
    public required string OutputDirectory { get; init; }

    /// <summary>The effective working directory, falling back to the project path if missing.</summary>
    public string ResolveWorkingDirectory() =>
        Directory.Exists(WorkingDirectory) ? WorkingDirectory : Project.Path;
}

/// <summary>
/// Runs a project's existing test suite to establish a baseline, collecting a
/// machine-readable report in a standard format (trx / Jest-Vitest JSON).
/// </summary>
public interface ITestRunner
{
    /// <summary>True when this runner handles the given project's framework.</summary>
    bool CanRun(DetectedProject project);

    /// <summary>Execute the baseline tests described by <paramref name="context"/> and return a parsed summary.</summary>
    Task<BaselineResult> RunAsync(
        TestExecutionContext context,
        IProgressReporter progress,
        CancellationToken cancellationToken = default);
}
