using System.Text.Json;
using Microsoft.Extensions.Options;
using TestConfidenceAgent.Core.Abstractions;
using TestConfidenceAgent.Core.Configuration;
using TestConfidenceAgent.Core.Process;
using TestConfidenceAgent.Core.Testing;

namespace TestConfidenceAgent.Core.Stryker;

/// <summary>Result of a deterministic Stryker scaffolding attempt.</summary>
public sealed record StrykerScaffoldResult
{
    public required bool Success { get; init; }
    public required IReadOnlyList<string> Steps { get; init; }

    /// <summary>Files this scaffolding newly created (tool manifest, stryker-config.json).
    /// Safe to delete on in-place cleanup because they did not exist beforehand.</summary>
    public IReadOnlyList<string> CreatedFiles { get; init; } = [];

    /// <summary>Pre-existing files this scaffolding edited (e.g. a tool manifest we added Stryker to).
    /// On in-place cleanup these must be restored to their original content, not deleted.</summary>
    public IReadOnlyList<string> ModifiedFiles { get; init; } = [];

    public string? Message { get; init; }
}

/// <summary>Result of a Stryker mutation run, including the located report files.</summary>
public sealed record StrykerRunResult
{
    public required bool Success { get; init; }

    /// <summary>The machine-readable per-mutant report (mutation-report.json).</summary>
    public string? MutationReportPath { get; init; }

    /// <summary>The browsable HTML report Stryker emits alongside the JSON, when present.</summary>
    public string? MutationHtmlReportPath { get; init; }

    public required string Output { get; init; }
    public required TimeSpan Duration { get; init; }
}

/// <summary>
/// Wraps Stryker (.NET and JS). Instrumentation is deterministic: ensure a tool
/// manifest, install the Stryker tool, and write a <c>stryker-config.json</c> with the
/// json/html/progress reporters. The LLM is only invoked separately when this
/// deterministic path fails. Also runs the mutation pass and locates its JSON report.
/// </summary>
public sealed class StrykerRunner(IProcessRunner processRunner, IOptions<AgentOptions> options)
{
    private readonly AgentOptions _options = options.Value;

    /// <summary>Deterministically scaffold Stryker for a .NET project inside the worktree.</summary>
    public async Task<StrykerScaffoldResult> ScaffoldDotNetAsync(
        string worktreePath,
        IProgressReporter progress,
        CancellationToken cancellationToken = default)
    {
        var steps = new List<string>();
        var createdFiles = new List<string>();
        var modifiedFiles = new List<string>();

        // 1. Ensure a local tool manifest exists. `dotnet new tool-manifest` may place it at
        //    .config/dotnet-tools.json or, on some SDKs, at the repository root — check both.
        var manifestPath = new[]
            {
                Path.Combine(worktreePath, ".config", "dotnet-tools.json"),
                Path.Combine(worktreePath, "dotnet-tools.json"),
            }
            .FirstOrDefault(File.Exists)
            ?? Path.Combine(worktreePath, ".config", "dotnet-tools.json");
        var manifestExisted = File.Exists(manifestPath);

        // A pre-existing manifest is the developer's file — record it as modified so in-place
        // cleanup restores it (we add a dotnet-stryker entry and `tool update` rewrites it).
        if (manifestExisted)
        {
            modifiedFiles.Add(manifestPath);
        }

        if (!File.Exists(manifestPath))
        {
            var manifest = await RunAsync(worktreePath, "dotnet", ["new", "tool-manifest"], progress, cancellationToken);
            if (!manifest.Success)
            {
                return Fail(steps, $"Failed to create tool manifest: {manifest.StandardError.Trim()}");
            }
            steps.Add("Created dotnet tool manifest");
            // Re-resolve where the SDK actually wrote it (.config/ vs root) so cleanup targets the real file.
            manifestPath = new[]
                {
                    Path.Combine(worktreePath, ".config", "dotnet-tools.json"),
                    Path.Combine(worktreePath, "dotnet-tools.json"),
                }
                .FirstOrDefault(File.Exists) ?? manifestPath;
            createdFiles.Add(manifestPath);
        }
        else
        {
            steps.Add("Tool manifest already present");
        }

        // 2. Ensure a current dotnet-stryker. If the repo pins an old version (common), it may be
        //    incompatible with the installed .NET SDK (e.g. 4.7.0/3.9.2 fail to parse the csc
        //    command line on .NET 10), so update an existing entry to the latest rather than reuse it.
        // Pull dotnet-stryker explicitly from nuget.org. Many enterprise repos pin a private feed
        // in nuget.config (which doesn't host dotnet-stryker), causing tool install/update to fail
        // or hang on credential prompts; forcing the source avoids that and is non-interactive.
        string[] nugetSource = ["--add-source", "https://api.nuget.org/v3/index.json", "--ignore-failed-sources"];
        if (!ManifestContainsStryker(manifestPath))
        {
            var install = await RunAsync(worktreePath, "dotnet",
                ["tool", "install", "dotnet-stryker", .. nugetSource], progress, cancellationToken);
            if (!install.Success)
            {
                return Fail(steps, $"Failed to install dotnet-stryker: {install.StandardError.Trim()}");
            }
            steps.Add("Installed dotnet-stryker tool");
        }
        else
        {
            var update = await RunAsync(worktreePath, "dotnet",
                ["tool", "update", "dotnet-stryker", .. nugetSource], progress, cancellationToken);
            steps.Add(update.Success
                ? "Updated dotnet-stryker to the latest version (avoids old-version SDK incompatibilities)"
                : "dotnet-stryker already present (update skipped)");
        }

        // 3. Write a stryker-config.json with the standard reporters if absent.
        var configPath = Path.Combine(worktreePath, "stryker-config.json");
        if (!File.Exists(configPath))
        {
            WriteDefaultConfig(configPath);
            steps.Add("Wrote stryker-config.json (reporters: json, html, progress)");
            createdFiles.Add(configPath);
        }
        else
        {
            steps.Add("stryker-config.json already present");
        }

        return new StrykerScaffoldResult
        {
            Success = true,
            Steps = steps,
            CreatedFiles = createdFiles,
            ModifiedFiles = modifiedFiles,
        };
    }

    /// <summary>
    /// One mutation target: a source project to mutate, paired with <b>only</b> the green test
    /// projects that actually reference it. Pairing matters — handing Stryker a test project that
    /// doesn't reference the project-under-test makes it fail with "could not find an assembly
    /// reference to a mutable assembly", so each source must run with its own referencing suites.
    /// </summary>
    public sealed record StrykerTarget
    {
        public required string SourceProject { get; init; }
        public required IReadOnlyList<string> TestProjects { get; init; }
    }

    /// <summary>
    /// A plan for mutating a worktree: which green (baseline-passing) test projects drive the
    /// run, the per-source <see cref="Targets"/> (each source paired with its referencing suites),
    /// and which test projects were excluded because their baseline was not green.
    /// </summary>
    public sealed record StrykerPlan
    {
        public required string WorkingDirectory { get; init; }
        public required IReadOnlyList<string> GreenTestProjects { get; init; }
        public required IReadOnlyList<string> SourceProjects { get; init; }
        public required IReadOnlyList<StrykerTarget> Targets { get; init; }
        public required IReadOnlyList<string> ExcludedTestProjects { get; init; }
    }

    /// <summary>Restore local tools (Stryker) in the worktree before any mutation run.</summary>
    public Task RestoreToolsAsync(string worktreePath, IProgressReporter progress, CancellationToken ct) =>
        RunAsync(worktreePath, "dotnet", ["tool", "restore"], progress, ct);

    /// <summary>
    /// Cheap "can we even restore this?" probe with a short timeout. Targets the repo's solution (or,
    /// failing that, a project) — NOT a bare <c>dotnet restore</c> in the worktree root, because many
    /// repos keep their solution in a subdirectory and a bare restore there fails with MSB1003 (which
    /// is not a feed problem). Lets the caller skip genuinely unrestorable repos in seconds.
    /// </summary>
    public async Task<(bool Ok, string Message)> RestorePreflightAsync(
        string worktreePath, IProgressReporter progress, CancellationToken cancellationToken = default)
    {
        var target = FindRestoreTarget(worktreePath);
        var args = target is null ? new List<string> { "restore" } : ["restore", target];

        var result = await processRunner.RunAsync(new ProcessRequest
        {
            FileName = "dotnet",
            Arguments = args,
            WorkingDirectory = worktreePath,
            Timeout = _options.RestorePreflightTimeout,
        }, _ => { }, cancellationToken);

        if (result.Success)
        {
            return (true, string.Empty);
        }

        var why = result.TimedOut
            ? $"restore timed out after {_options.RestorePreflightTimeout.TotalSeconds:0}s"
            : TailText(result.CombinedOutput);
        return (false, why);
    }

    /// <summary>Pick something concrete to restore: a solution anywhere in the worktree, else a project.</summary>
    private static string? FindRestoreTarget(string worktreePath)
    {
        if (!Directory.Exists(worktreePath))
        {
            return null;
        }

        bool Usable(string p) =>
            !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}") &&
            !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}");

        // Prefer the shallowest solution (root first), then any solution, then a project file.
        var solution = Directory.EnumerateFiles(worktreePath, "*.sln", SearchOption.AllDirectories)
            .Concat(Directory.EnumerateFiles(worktreePath, "*.slnx", SearchOption.AllDirectories))
            .Where(Usable)
            .OrderBy(p => p.Count(c => c == Path.DirectorySeparatorChar))
            .ThenBy(p => p, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
        return solution ?? ProjectInspector.EnumerateCsproj(worktreePath)
            .OrderBy(p => p.Count(c => c == Path.DirectorySeparatorChar))
            .FirstOrDefault();
    }

    private static string TailText(string text, int lines = 4)
    {
        var split = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        return string.Join(" ", split.TakeLast(lines)).Trim();
    }

    /// <summary>
    /// Plan the mutation run: restrict to the green test projects (so failing/infra suites are
    /// excluded), and target every source project those green suites reference — maximising the
    /// passing tests applied to each mutated project.
    /// </summary>
    public static StrykerPlan PlanRun(string worktreePath, IReadOnlySet<string>? greenSuiteNames)
    {
        var testProjects = ProjectInspector.EnumerateCsproj(worktreePath)
            .Where(ProjectInspector.IsTestProject)
            .ToList();

        var green = OrderTestProjects(testProjects
            .Where(p => greenSuiteNames is null || greenSuiteNames.Contains(Path.GetFileNameWithoutExtension(p)))
            .ToList());

        var excluded = testProjects
            .Where(p => !green.Contains(p))
            .Select(Path.GetFileNameWithoutExtension)
            .ToList();

        // Map each source project to the green test projects that reference it. A source may be
        // referenced by several suites; mutate it with exactly that set (ordered unit-first) so
        // Stryker always gets a covering test and never an unrelated one.
        var targets = green
            .SelectMany(test => ProjectInspector.SourceReferences(test).Select(src => (test, src)))
            .GroupBy(x => Path.GetFileName(x.src), StringComparer.OrdinalIgnoreCase)
            .Select(g => new StrykerTarget
            {
                SourceProject = g.First().src,
                TestProjects = OrderTestProjects(g.Select(x => x.test).Distinct().ToList()),
            })
            .OrderBy(t => Path.GetFileName(t.SourceProject), StringComparer.OrdinalIgnoreCase)
            .ToList();

        var sources = targets.Select(t => t.SourceProject).ToList();

        return new StrykerPlan
        {
            WorkingDirectory = green.Count > 0 ? Path.GetDirectoryName(green[0])! : worktreePath,
            GreenTestProjects = green,
            SourceProjects = sources,
            Targets = targets,
            ExcludedTestProjects = excluded!,
        };
    }

    /// <summary>
    /// Run Stryker once, mutating <paramref name="target"/>'s source project with exactly the
    /// green test projects that reference it. All referencing suites are passed explicitly via
    /// <c>--test-project</c> (none left implicit): this both restricts Stryker to covering suites
    /// (avoiding "could not find a mutable assembly") and bypasses cwd auto-discovery (avoiding
    /// "expected exactly one .csproj" when a repo has a stray/backup project beside the real one).
    /// </summary>
    public async Task<StrykerRunResult> RunMutationAsync(
        StrykerTarget target,
        string worktreePath,
        IProgressReporter progress,
        CancellationToken cancellationToken = default)
    {
        var args = new List<string>
        {
            "stryker", "--reporter", "json", "--reporter", "html", "--reporter", "progress",
            "--project", Path.GetFileName(target.SourceProject),
            // Cap Stryker's own test-runner concurrency so that, with several repos mutating at
            // once, total CPU use stays near the core count instead of oversubscribing.
            "--concurrency", _options.StrykerConcurrency.ToString(),
        };

        // Pass every referencing test project explicitly (absolute paths) so Stryker never has to
        // auto-discover one from the working directory.
        foreach (var testProject in target.TestProjects)
        {
            args.Add("--test-project");
            args.Add(testProject);
        }

        // Run from a referencing test project's directory so solution/project resolution behaves
        // as it does for the suites that already work.
        var workingDirectory = target.TestProjects.Count > 0
            ? Path.GetDirectoryName(target.TestProjects[0])!
            : worktreePath;

        progress.Info($"(cwd {Path.GetFileName(workingDirectory)}) mutate {Path.GetFileName(target.SourceProject)} " +
                      $"with {target.TestProjects.Count} suite(s)");

        // Stamp the run's start so we only accept a report THIS run produced. Without this, a repo
        // with several source projects would re-collect a previous project's report when the current
        // run produced none — silently duplicating one project's score across all of them. A small
        // tolerance absorbs filesystem/clock skew.
        var notBefore = DateTime.UtcNow.AddSeconds(-5);

        var result = await processRunner.RunAsync(new ProcessRequest
        {
            FileName = "dotnet",
            Arguments = args,
            WorkingDirectory = workingDirectory,
            Timeout = _options.ProcessTimeout,
        }, line => progress.Info(line), cancellationToken);

        // Scope the search to this run's working directory (where Stryker wrote StrykerOutput) and
        // require the report to be newer than the run start — both guard against picking up a
        // sibling source project's report when several are mutated in the same checkout.
        var report = LocateMutationReport(workingDirectory, notBefore)
            ?? LocateMutationReport(worktreePath, notBefore);
        var htmlReport = LocateMutationHtmlReport(workingDirectory, notBefore)
            ?? LocateMutationHtmlReport(worktreePath, notBefore);
        return new StrykerRunResult
        {
            Success = result.Success && report is not null,
            MutationReportPath = report,
            MutationHtmlReportPath = htmlReport,
            Output = result.CombinedOutput,
            Duration = result.Duration,
        };
    }

    /// <summary>Order test projects so a unit suite is first (becomes the working directory).</summary>
    private static List<string> OrderTestProjects(List<string> testProjects)
    {
        int Rank(string p)
        {
            var name = Path.GetFileNameWithoutExtension(p);
            if (name.Contains("unit", StringComparison.OrdinalIgnoreCase)) return 0;
            if (name.Contains("integration", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("e2e", StringComparison.OrdinalIgnoreCase)) return 2;
            return 1;
        }
        return testProjects.OrderBy(Rank).ThenBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// Find the most recent mutation-report.json under <paramref name="searchRoot"/>. Stryker
    /// writes it to a <c>StrykerOutput</c> folder relative to its working directory, which —
    /// because we run from the test project directory — may be nested. Pass <paramref name="notBefore"/>
    /// to reject stale reports from an earlier source project's run in the same checkout.
    /// </summary>
    public static string? LocateMutationReport(string searchRoot, DateTime? notBefore = null) =>
        LocateNewestReport(searchRoot, notBefore, "mutation-report.json",
            name => name.Equals("mutation-report.json", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Find the most recent browsable HTML report Stryker emits (<c>mutation-report.html</c>, or
    /// <c>mutation.html</c> on some versions) under a <c>StrykerOutput</c> folder. Collected
    /// alongside the JSON so the per-mutant detail survives worktree/in-place cleanup as context.
    /// </summary>
    public static string? LocateMutationHtmlReport(string searchRoot, DateTime? notBefore = null) =>
        LocateNewestReport(searchRoot, notBefore, "*.html",
            name => name.Contains("mutation", StringComparison.OrdinalIgnoreCase));

    private static string? LocateNewestReport(
        string searchRoot, DateTime? notBefore, string pattern, Func<string, bool> nameMatch)
    {
        if (!Directory.Exists(searchRoot))
        {
            return null;
        }

        return Directory.EnumerateFiles(searchRoot, pattern, SearchOption.AllDirectories)
            .Where(p => p.Contains("StrykerOutput", StringComparison.OrdinalIgnoreCase))
            .Where(p => nameMatch(Path.GetFileName(p)))
            .Select(p => new FileInfo(p))
            .Where(f => notBefore is null || f.LastWriteTimeUtc >= notBefore.Value)
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .FirstOrDefault()?.FullName;
    }

    private static bool ManifestContainsStryker(string manifestPath)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
            return doc.RootElement.TryGetProperty("tools", out var tools)
                && tools.EnumerateObject().Any(t => t.Name.Contains("stryker", StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return false;
        }
    }

    private static void WriteDefaultConfig(string configPath)
    {
        var config = new
        {
            stryker_config = new
            {
                reporters = new[] { "json", "html", "progress" },
                thresholds = new { high = 80, low = 60, @break = 0 },
            },
        };

        // Stryker expects the property name "stryker-config"; emit it explicitly.
        var json = JsonSerializer.Serialize(config, new JsonSerializerOptions { WriteIndented = true })
            .Replace("stryker_config", "stryker-config");
        File.WriteAllText(configPath, json);
    }

    private async Task<ProcessResult> RunAsync(
        string cwd, string file, IReadOnlyList<string> args, IProgressReporter progress, CancellationToken ct) =>
        await processRunner.RunAsync(new ProcessRequest
        {
            FileName = file,
            Arguments = args,
            WorkingDirectory = cwd,
            Timeout = _options.ProcessTimeout,
        }, line => progress.Info(line), ct);

    private static StrykerScaffoldResult Fail(List<string> steps, string message) =>
        new() { Success = false, Steps = steps, Message = message };
}
