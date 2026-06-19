using TestConfidenceAgent.Core.Abstractions;
using TestConfidenceAgent.Core.Process;

namespace TestConfidenceAgent.ComponentTests;

/// <summary>No-op progress reporter for component tests.</summary>
public sealed class NullProgressReporter : IProgressReporter
{
    public void Step(string message) { }
    public void Info(string message) { }
    public void Success(string message) { }
    public void Warn(string message) { }
    public void Error(string message) { }
}

/// <summary>
/// A process runner that simulates the dotnet/git toolchain by producing the report
/// files real tools would, so the full pipeline can be exercised deterministically and
/// quickly without invoking dotnet test, git worktree, or Stryker for real.
/// </summary>
public sealed class SimulatedToolchainProcessRunner : IProcessRunner
{
    // Thread-safe: repositories are processed in parallel.
    public System.Collections.Concurrent.ConcurrentBag<ProcessRequest> Invocations { get; } = [];

    public Task<ProcessResult> RunAsync(
        ProcessRequest request, Action<string>? onOutput = null, CancellationToken cancellationToken = default)
    {
        Invocations.Add(request);
        return Task.FromResult(Handle(request));
    }

    private static ProcessResult Handle(ProcessRequest request)
    {
        var args = request.Arguments.ToArray();

        if (request.FileName == "git" && args.Length >= 4 && args[0] == "worktree" && args[1] == "add")
        {
            // args: worktree add --detach <path> HEAD
            var worktreePath = args[3];
            CopyDirectory(request.WorkingDirectory, worktreePath);
            return Ok();
        }

        if (request.FileName == "git")
        {
            return Ok();
        }

        if (request.FileName == "dotnet")
        {
            if (args.Contains("tool-manifest"))
            {
                var manifest = Path.Combine(request.WorkingDirectory, ".config", "dotnet-tools.json");
                Directory.CreateDirectory(Path.GetDirectoryName(manifest)!);
                File.WriteAllText(manifest, "{\"version\":1,\"tools\":{}}");
                return Ok();
            }

            if (args.Contains("test"))
            {
                var idx = Array.IndexOf(args, "--results-directory");
                var dir = idx >= 0 ? args[idx + 1] : request.WorkingDirectory;
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, "dotnet-baseline.trx"),
                    """
                    <TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
                      <ResultSummary><Counters total="7" passed="7" failed="0"/></ResultSummary>
                    </TestRun>
                    """);
                return Ok();
            }

            if (args.Contains("stryker"))
            {
                var reports = Path.Combine(request.WorkingDirectory, "StrykerOutput", "run", "reports");
                Directory.CreateDirectory(reports);
                File.WriteAllText(Path.Combine(reports, "mutation-report.json"),
                    """
                    { "files": { "Demo.cs": { "mutants": [
                      { "id": "1", "status": "Killed" },
                      { "id": "2", "status": "Killed" },
                      { "id": "3", "status": "Killed" },
                      { "id": "4", "status": "Survived" }
                    ]}}}
                    """);
                return Ok();
            }

            return Ok();
        }

        return Ok();
    }

    private static ProcessResult Ok() => new()
    {
        ExitCode = 0,
        StandardOutput = string.Empty,
        StandardError = string.Empty,
        Duration = TimeSpan.FromMilliseconds(1),
    };

    private static void CopyDirectory(string source, string dest)
    {
        Directory.CreateDirectory(dest);
        foreach (var dir in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
        {
            if (dir.Contains(".git")) continue;
            Directory.CreateDirectory(dir.Replace(source, dest));
        }
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            if (file.Contains(".git")) continue;
            var target = file.Replace(source, dest);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }
}

/// <summary>Builds a throwaway directory tree containing a git repository fixture.</summary>
public static class Fixtures
{
    public static string NewTempDir()
    {
        var path = Path.Combine(Path.GetTempPath(), "tca-ct-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    /// <summary>
    /// Create a .NET repo fixture under <paramref name="root"/>: a .git marker, a solution,
    /// a source project, and a test project that references it (so the per-suite baseline and
    /// the mutation planner have something real to discover).
    /// </summary>
    public static string CreateDotNetRepo(string root, string name)
    {
        var repo = Path.Combine(root, name);
        Directory.CreateDirectory(Path.Combine(repo, ".git"));
        File.WriteAllText(Path.Combine(repo, $"{name}.sln"), "Microsoft Visual Studio Solution File");

        var srcDir = Path.Combine(repo, "src", "Demo");
        Directory.CreateDirectory(srcDir);
        File.WriteAllText(Path.Combine(srcDir, "Demo.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\"></Project>");
        File.WriteAllText(Path.Combine(srcDir, "Demo.cs"), "public class Demo { public int Add(int a, int b) => a + b; }");

        var testDir = Path.Combine(repo, "tests", "Demo.Tests");
        Directory.CreateDirectory(testDir);
        File.WriteAllText(Path.Combine(testDir, "Demo.Tests.csproj"),
            "<Project Sdk=\"Microsoft.NET.Sdk\"><ItemGroup>" +
            "<PackageReference Include=\"Microsoft.NET.Test.Sdk\" Version=\"17.0.0\" />" +
            "<ProjectReference Include=\"..\\..\\src\\Demo\\Demo.csproj\" />" +
            "</ItemGroup></Project>");
        File.WriteAllText(Path.Combine(testDir, "DemoTests.cs"), "public class DemoTests { }");

        return repo;
    }
}
