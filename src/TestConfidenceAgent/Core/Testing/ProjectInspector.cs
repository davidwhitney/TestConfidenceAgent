using System.Text.RegularExpressions;

namespace TestConfidenceAgent.Core.Testing;

/// <summary>
/// Deterministic helpers for inspecting .NET project files: enumerating them,
/// recognising test projects, and reading their project references. Shared by the
/// baseline test runner and the Stryker runner so they agree on what is a test project.
/// </summary>
public static partial class ProjectInspector
{
    /// <summary>Enumerate all .csproj files under <paramref name="root"/>, skipping bin/obj.</summary>
    public static IEnumerable<string> EnumerateCsproj(string root)
    {
        if (!Directory.Exists(root))
        {
            yield break;
        }

        foreach (var file in Directory.EnumerateFiles(root, "*.csproj", SearchOption.AllDirectories))
        {
            if (!file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}") &&
                !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            {
                yield return file;
            }
        }
    }

    /// <summary>True when a csproj looks like a test project (test SDK, test marker, or name).</summary>
    /// <summary>
    /// True only for a <em>runnable</em> test project — one that references a test host/adapter
    /// (VSTest's <c>Microsoft.NET.Test.Sdk</c>, the newer <c>Microsoft.Testing.Platform</c>, or a
    /// framework test adapter) or is explicitly marked <c>&lt;IsTestProject&gt;true</c>.
    /// Crucially it does NOT match on the project name: helper/support libraries such as
    /// <c>*.TestUtilities</c>, <c>*.TestData</c>, <c>*.Tests.Shared</c> or <c>*.TestTool</c> contain
    /// no tests, and running <c>dotnet test</c> on them just produces empty/no results.
    /// </summary>
    public static bool IsTestProject(string csprojPath)
    {
        try
        {
            var text = File.ReadAllText(csprojPath);
            if (text.Contains("<IsTestProject>false", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return text.Contains("<IsTestProject>true", StringComparison.OrdinalIgnoreCase)
                || text.Contains("Microsoft.NET.Test.Sdk", StringComparison.OrdinalIgnoreCase)
                || text.Contains("Microsoft.Testing.Platform", StringComparison.OrdinalIgnoreCase)
                || text.Contains("xunit.runner.visualstudio", StringComparison.OrdinalIgnoreCase)
                || text.Contains("NUnit3TestAdapter", StringComparison.OrdinalIgnoreCase)
                || text.Contains("MSTest.TestAdapter", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Resolve the absolute paths of a project's &lt;ProjectReference&gt; entries.</summary>
    public static IReadOnlyList<string> ReadProjectReferences(string csprojPath)
    {
        var dir = Path.GetDirectoryName(csprojPath)!;
        string text;
        try { text = File.ReadAllText(csprojPath); }
        catch { return []; }

        var references = new List<string>();
        foreach (Match m in ProjectReferenceRegex().Matches(text))
        {
            var rel = m.Groups[1].Value.Replace('\\', Path.DirectorySeparatorChar);
            references.Add(Path.GetFullPath(Path.Combine(dir, rel)));
        }
        return references;
    }

    /// <summary>The source (non-test) projects a test project references.</summary>
    public static IReadOnlyList<string> SourceReferences(string testCsprojPath) =>
        ReadProjectReferences(testCsprojPath).Where(r => !IsTestProject(r)).ToList();

    /// <summary>
    /// True when a test project will produce coverage via <c>--collect:"XPlat Code Coverage"</c>,
    /// i.e. it references <c>coverlet.collector</c>. Checks the project file itself and any
    /// ancestor <c>Directory.Build.props</c> (so shared/centrally-managed references count too).
    /// </summary>
    public static bool ReferencesCoverletCollector(string csprojPath)
    {
        const string marker = "coverlet.collector";

        if (FileContains(csprojPath, marker))
        {
            return true;
        }

        var dir = Path.GetDirectoryName(Path.GetFullPath(csprojPath));
        while (!string.IsNullOrEmpty(dir))
        {
            var props = Path.Combine(dir, "Directory.Build.props");
            if (File.Exists(props) && FileContains(props, marker))
            {
                return true;
            }
            dir = Path.GetDirectoryName(dir);
        }

        return false;
    }

    private static bool FileContains(string path, string text)
    {
        try
        {
            return File.ReadAllText(path).Contains(text, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    [GeneratedRegex("ProjectReference\\s+Include=\"([^\"]+)\"")]
    private static partial Regex ProjectReferenceRegex();
}
