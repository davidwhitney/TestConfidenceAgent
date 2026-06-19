using System.ComponentModel;
using Spectre.Console.Cli;
using TestConfidenceAgent.Core.Configuration;
using TestConfidenceAgent.Core.Discovery;

namespace TestConfidenceAgent.Cli.Settings;

/// <summary>Options shared by every scanning command: root path, output dir, and glob scoping.</summary>
public class BaseSettings : CommandSettings
{
    [CommandArgument(0, "[root]")]
    [Description("Directory root to scan for git repositories. Defaults to the configured root or the current directory.")]
    public string? Root { get; init; }

    [CommandOption("-o|--output <DIR>")]
    [Description("Output directory for reports and artifacts.")]
    public string? Output { get; init; }

    [CommandOption("-g|--glob <PATTERN>")]
    [Description("Glob pattern (relative to root) selecting which repositories to process. Repeatable.")]
    public string[] Glob { get; init; } = [];

    [CommandOption("--exclude <PATTERN>")]
    [Description("Glob pattern to exclude. Repeatable.")]
    public string[] Exclude { get; init; } = [];

    /// <summary>Resolve the effective root path against configuration defaults.</summary>
    public string ResolveRoot(AgentOptions options) =>
        Path.GetFullPath(Root ?? options.RootPath);

    /// <summary>Resolve the effective output path against configuration defaults.</summary>
    public string ResolveOutput(AgentOptions options) =>
        Path.GetFullPath(Output ?? options.OutputPath);

    /// <summary>Build a <see cref="GlobScope"/> from CLI globs, falling back to configured defaults.</summary>
    public GlobScope ResolveScope(AgentOptions options)
    {
        var includes = Glob.Length > 0 ? Glob : options.IncludeGlobs.ToArray();
        var excludes = options.ExcludeGlobs.Concat(Exclude).ToArray();
        return new GlobScope(includes, excludes);
    }
}

/// <summary>Adds LLM strategy/model overrides and a single-repo filter to a scanning command.</summary>
public class PipelineSettings : BaseSettings
{
    [CommandOption("-r|--repo <SLUG_OR_PATH>")]
    [Description("Narrow to a single repository by slug or relative path.")]
    public string? Repo { get; init; }

    [CommandOption("-p|--parallelism <N>")]
    [Description("How many repositories to process concurrently. Defaults to half the CPU cores.")]
    public int? Parallelism { get; init; }

    [CommandOption("--resume")]
    [Description("Skip repositories/projects whose result is already in the output dir, to resume an interrupted run.")]
    public bool Resume { get; init; }

    [CommandOption("--worktree")]
    [Description("Instrument and mutate inside an isolated git worktree instead of the repo checkout. Off by default — a fresh worktree can miss uncommitted/generated files some builds need.")]
    public bool Worktree { get; init; }

    /// <summary>Apply CLI overrides (parallelism, worktree) onto the shared options instance.</summary>
    public void ApplyOverrides(AgentOptions options)
    {
        if (Parallelism is > 0)
        {
            options.MaxParallelism = Parallelism.Value;
        }
        if (Worktree)
        {
            options.UseWorktree = true;
        }
    }
}
