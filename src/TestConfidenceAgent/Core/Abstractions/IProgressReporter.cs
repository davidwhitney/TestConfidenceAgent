namespace TestConfidenceAgent.Core.Abstractions;

/// <summary>
/// Sink for human-facing progress during long-running command execution.
/// Implemented over Spectre.Console for the CLI, and as a no-op/collecting
/// reporter for tests so core commands stay decoupled from the console.
/// </summary>
public interface IProgressReporter
{
    /// <summary>Emit a top-level step message (e.g. "Scanning repositories").</summary>
    void Step(string message);

    /// <summary>Emit an informational sub-message nested under the current step.</summary>
    void Info(string message);

    /// <summary>Emit a success message.</summary>
    void Success(string message);

    /// <summary>Emit a non-fatal warning.</summary>
    void Warn(string message);

    /// <summary>Emit an error message (does not throw).</summary>
    void Error(string message);
}
