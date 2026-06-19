namespace TestConfidenceAgent.Core.Process;

/// <summary>Request describing an external process to execute.</summary>
public sealed record ProcessRequest
{
    public required string FileName { get; init; }
    public IReadOnlyList<string> Arguments { get; init; } = [];
    public required string WorkingDirectory { get; init; }
    public IReadOnlyDictionary<string, string> Environment { get; init; } =
        new Dictionary<string, string>();

    /// <summary>Hard timeout. When elapsed the process is killed and <see cref="ProcessResult.TimedOut"/> is set.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(30);
}

/// <summary>Result of executing an external process.</summary>
public sealed record ProcessResult
{
    public required int ExitCode { get; init; }
    public required string StandardOutput { get; init; }
    public required string StandardError { get; init; }
    public bool TimedOut { get; init; }
    public required TimeSpan Duration { get; init; }

    public bool Success => ExitCode == 0 && !TimedOut;

    /// <summary>Combined stdout + stderr, useful for logging and LLM context.</summary>
    public string CombinedOutput =>
        string.IsNullOrEmpty(StandardError) ? StandardOutput : $"{StandardOutput}\n{StandardError}";
}

/// <summary>
/// Abstraction over external process execution so commands can be unit-tested
/// with a fake runner instead of spawning real processes.
/// </summary>
public interface IProcessRunner
{
    /// <summary>Run a process to completion, streaming output lines to <paramref name="onOutput"/> if supplied.</summary>
    Task<ProcessResult> RunAsync(
        ProcessRequest request,
        Action<string>? onOutput = null,
        CancellationToken cancellationToken = default);
}
