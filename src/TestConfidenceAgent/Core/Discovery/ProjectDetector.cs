using System.Text.Json;
using Microsoft.Extensions.Options;
using TestConfidenceAgent.Core.Configuration;

namespace TestConfidenceAgent.Core.Discovery;

/// <summary>
/// Inspects a repository directory to identify instrumentable projects and their
/// baseline test frameworks. Detection is purely deterministic (file presence and
/// project-file inspection). JavaScript/TypeScript detection is gated behind
/// <see cref="AgentOptions.EnableJavaScript"/> (off by default).
/// </summary>
public sealed class ProjectDetector(IOptions<AgentOptions> options)
{
    private static readonly string[] PrunedDirectoryNames =
        ["bin", "obj", "node_modules", ".git", ".vs", ".idea", "StrykerOutput", "tca-output"];

    private readonly bool _enableJavaScript = options.Value.EnableJavaScript;

    /// <summary>Detect .NET (and, when enabled, JavaScript/TypeScript) projects in <paramref name="repoPath"/>.</summary>
    public IReadOnlyList<DetectedProject> Detect(string repoPath)
    {
        var projects = new List<DetectedProject>();
        projects.AddRange(DetectDotNet(repoPath));
        if (_enableJavaScript)
        {
            projects.AddRange(DetectJavaScript(repoPath));
        }
        return projects;
    }

    private static IEnumerable<DetectedProject> DetectDotNet(string repoPath)
    {
        // Prefer solution files; fall back to standalone csproj if no solution exists.
        var solutions = EnumerateFiles(repoPath, f =>
            f.EndsWith(".sln", StringComparison.OrdinalIgnoreCase) ||
            f.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase)).ToList();

        if (solutions.Count > 0)
        {
            foreach (var solution in solutions)
            {
                yield return new DetectedProject
                {
                    Kind = ProjectKind.DotNet,
                    Path = solution,
                    TestFramework = TestFramework.DotNet,
                    Name = Path.GetFileName(solution),
                };
            }

            yield break;
        }

        var projectFiles = EnumerateFiles(repoPath, f =>
            f.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) ||
            f.EndsWith(".fsproj", StringComparison.OrdinalIgnoreCase)).ToList();

        if (projectFiles.Count > 0)
        {
            // Represent the repo by its directory; Stryker can target the folder.
            yield return new DetectedProject
            {
                Kind = ProjectKind.DotNet,
                Path = repoPath,
                TestFramework = TestFramework.DotNet,
                Name = Path.GetFileName(repoPath.TrimEnd(Path.DirectorySeparatorChar)),
            };
        }
    }

    private static IEnumerable<DetectedProject> DetectJavaScript(string repoPath)
    {
        var packageJsons = EnumerateFiles(repoPath, f =>
            Path.GetFileName(f).Equals("package.json", StringComparison.OrdinalIgnoreCase));

        foreach (var packageJson in packageJsons)
        {
            var framework = DetectJsTestFramework(packageJson);
            if (framework == TestFramework.Unknown)
            {
                continue;
            }

            var directory = Path.GetDirectoryName(packageJson)!;
            yield return new DetectedProject
            {
                Kind = ProjectKind.JavaScript,
                Path = directory,
                TestFramework = framework,
                Name = Path.GetFileName(directory.TrimEnd(Path.DirectorySeparatorChar)),
            };
        }
    }

    /// <summary>Inspect a package.json's dependencies/scripts to pick vitest or jest.</summary>
    public static TestFramework DetectJsTestFramework(string packageJsonPath)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(packageJsonPath));
            var root = doc.RootElement;

            var dependencyNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var section in new[] { "dependencies", "devDependencies" })
            {
                if (root.TryGetProperty(section, out var deps) && deps.ValueKind == JsonValueKind.Object)
                {
                    foreach (var dep in deps.EnumerateObject())
                    {
                        dependencyNames.Add(dep.Name);
                    }
                }
            }

            var scriptText = string.Empty;
            if (root.TryGetProperty("scripts", out var scripts) && scripts.ValueKind == JsonValueKind.Object)
            {
                scriptText = string.Join(" ", scripts.EnumerateObject().Select(s => s.Value.GetString()));
            }

            if (dependencyNames.Contains("vitest") || scriptText.Contains("vitest", StringComparison.OrdinalIgnoreCase))
            {
                return TestFramework.Vitest;
            }

            if (dependencyNames.Contains("jest") || scriptText.Contains("jest", StringComparison.OrdinalIgnoreCase))
            {
                return TestFramework.Jest;
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            // Malformed or unreadable package.json — treat as no detectable framework.
        }

        return TestFramework.Unknown;
    }

    private static IEnumerable<string> EnumerateFiles(string root, Func<string, bool> predicate)
    {
        var stack = new Stack<string>();
        stack.Push(root);

        while (stack.Count > 0)
        {
            var current = stack.Pop();

            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(current);
            }
            catch (UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var file in files)
            {
                if (predicate(file))
                {
                    yield return file;
                }
            }

            IEnumerable<string> dirs;
            try
            {
                dirs = Directory.EnumerateDirectories(current);
            }
            catch (UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var dir in dirs)
            {
                var name = Path.GetFileName(dir);
                if (!PrunedDirectoryNames.Contains(name, StringComparer.OrdinalIgnoreCase))
                {
                    stack.Push(dir);
                }
            }
        }
    }
}
