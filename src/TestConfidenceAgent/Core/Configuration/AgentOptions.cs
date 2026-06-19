namespace TestConfidenceAgent.Core.Configuration;

/// <summary>
/// Strongly-typed configuration bound from <c>appsettings.json</c>, environment
/// variables (prefix <c>TCA_</c>) and CLI overrides. Registered via the options pattern.
/// </summary>
public sealed class AgentOptions
{
    public const string SectionName = "TestConfidenceAgent";

    /// <summary>Root directory to scan when none is supplied on the command line.</summary>
    public string RootPath { get; set; } = ".";

    /// <summary>Directory where all run artifacts and reports are written.</summary>
    public string OutputPath { get; set; } = "./tca-output";

    /// <summary>Glob patterns (relative to root) used to narrow which repositories are processed.</summary>
    public List<string> IncludeGlobs { get; set; } = ["**"];

    /// <summary>Glob patterns excluded from processing.</summary>
    public List<string> ExcludeGlobs { get; set; } =
        ["**/bin/**", "**/obj/**", "**/node_modules/**"];

    /// <summary>
    /// Run instrumentation and mutation inside an isolated git <c>worktree</c> instead of the
    /// repository checkout. <b>Off by default</b>: a fresh worktree omits uncommitted/generated
    /// files (build-time codegen, local config) that some builds depend on, which makes builds
    /// fail in the worktree that succeed in place. By default the tool therefore operates on the
    /// real checkout and cleans up its own scaffolding afterwards. Enable this for full isolation
    /// when the repositories build cleanly from a pristine checkout.
    /// </summary>
    public bool UseWorktree { get; set; }

    /// <summary>
    /// Keep instrumentation artifacts after a run instead of cleaning them up (useful for
    /// debugging). Applies both to git worktrees (when <see cref="UseWorktree"/> is on) and to
    /// the in-place scaffolding (Stryker config/output, injected coverlet references) otherwise.
    /// </summary>
    public bool KeepWorktrees { get; set; }

    /// <summary>
    /// Detect and process JavaScript/TypeScript projects. Off by default — this tool focuses on
    /// .NET mutation testing, and Stryker-JS instrumentation isn't automated, so JS repos only add
    /// noise. Flip on to re-enable Vitest/Jest baseline detection.
    /// </summary>
    public bool EnableJavaScript { get; set; }

    /// <summary>
    /// During instrumentation, inject <c>coverlet.collector</c> into test projects that lack it
    /// (in the disposable worktree only) so the baseline run produces code coverage by default.
    /// </summary>
    public bool AddCoverletCollector { get; set; } = true;

    /// <summary>Version of coverlet.collector to inject when <see cref="AddCoverletCollector"/> is on.</summary>
    public string CoverletCollectorVersion { get; set; } = "10.0.1";

    /// <summary>Per-process timeout for test and Stryker runs.</summary>
    public TimeSpan ProcessTimeout { get; set; } = TimeSpan.FromMinutes(30);

    /// <summary>
    /// How many repositories to process concurrently. Each repo is isolated (own worktree and
    /// output folder), so this scales across cores. Defaults to half the available cores;
    /// concurrent Stryker runs each get <c>cores / parallelism</c> via Stryker's --concurrency,
    /// keeping total CPU use near the core count rather than oversubscribing.
    /// </summary>
    public int MaxParallelism { get; set; } = Math.Max(1, Environment.ProcessorCount / 2);

    /// <summary>The per-Stryker-run test concurrency, derived from cores and <see cref="MaxParallelism"/>.</summary>
    public int StrykerConcurrency => Math.Max(1, Environment.ProcessorCount / Math.Max(1, MaxParallelism));

    /// <summary>
    /// Before the (expensive) Stryker run, probe <c>dotnet restore</c> with a short timeout. If a
    /// repo's NuGet feed is unreachable/unauthorized, this fails in seconds and the repo is skipped
    /// with a clear reason — rather than Stryker burning the full <see cref="ProcessTimeout"/>.
    /// </summary>
    public bool RestorePreflight { get; set; } = true;

    /// <summary>Short timeout for the restore preflight probe.</summary>
    public TimeSpan RestorePreflightTimeout { get; set; } = TimeSpan.FromMinutes(2);
}
