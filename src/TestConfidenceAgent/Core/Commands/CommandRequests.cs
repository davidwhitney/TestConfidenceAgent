using TestConfidenceAgent.Core.Discovery;

namespace TestConfidenceAgent.Core.Commands;

/// <summary>Fields common to every command: where to scan, where to write, and how to scope.</summary>
public abstract record CommandRequest
{
    /// <summary>Root directory to operate on.</summary>
    public required string RootPath { get; init; }

    /// <summary>Output directory for artifacts and reports.</summary>
    public required string OutputPath { get; init; }

    /// <summary>Glob scope narrowing which repositories are processed.</summary>
    public GlobScope Scope { get; init; } = GlobScope.Default;

    /// <summary>
    /// When true, skip work already recorded in the output directory (a repo/project whose stage
    /// result is already present), so an interrupted run can be resumed without redoing it.
    /// </summary>
    public bool Resume { get; init; }
}

/// <summary>Request for <see cref="RepositoryIndexCommand"/>.</summary>
public sealed record RepositoryIndexRequest : CommandRequest;

/// <summary>Request for <see cref="DetectAndExecuteTestsCommand"/>. When <see cref="RepoFilter"/> is set,
/// only the matching repository slug/relative path is processed.</summary>
public sealed record DetectAndExecuteTestsRequest : CommandRequest
{
    public string? RepoFilter { get; init; }
}

/// <summary>Request for <see cref="InstrumentCommand"/>.</summary>
public sealed record InstrumentRequest : CommandRequest
{
    public string? RepoFilter { get; init; }
}

/// <summary>Request for <see cref="ExecuteMutantsCommand"/>.</summary>
public sealed record ExecuteMutantsRequest : CommandRequest
{
    public string? RepoFilter { get; init; }
}

/// <summary>Request for <see cref="RenderReportCommand"/>. Only needs the output directory.</summary>
public sealed record RenderReportRequest
{
    public required string OutputPath { get; init; }
}

/// <summary>Request for <see cref="EvaluateCommand"/> — the full pipeline.</summary>
public sealed record EvaluateRequest : CommandRequest
{
    public string? RepoFilter { get; init; }

    /// <summary>When true, skip scanning/testing/instrumentation and only render the report from existing output.</summary>
    public bool ReportOnly { get; init; }
}
