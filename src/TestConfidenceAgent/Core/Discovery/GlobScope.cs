using Microsoft.Extensions.FileSystemGlobbing;

namespace TestConfidenceAgent.Core.Discovery;

/// <summary>
/// Wraps <see cref="Matcher"/> to decide whether a path (relative to a scan root)
/// is in scope. Used to narrow every command to a subset of repositories via
/// standard glob patterns supplied on the CLI.
/// </summary>
public sealed class GlobScope
{
    private readonly Matcher _matcher;
    private readonly bool _includesRoot;

    public GlobScope(IEnumerable<string> includeGlobs, IEnumerable<string> excludeGlobs)
    {
        var includes = includeGlobs.ToList();
        if (includes.Count == 0)
        {
            includes = ["**"];
        }

        // The globbing matcher works on file-like paths and never matches the root token ".".
        // Treat the scan root as in scope when an include is a match-all ("**", "*" or ".").
        _includesRoot = includes.Any(p => p is "**" or "*" or "." or "./**" or "**/*");

        _matcher = new Matcher(StringComparison.OrdinalIgnoreCase);
        _matcher.AddIncludePatterns(includes);
        _matcher.AddExcludePatterns(excludeGlobs);
    }

    /// <summary>Default scope: include everything, exclude common build/dependency folders.</summary>
    public static GlobScope Default { get; } =
        new(["**"], ["**/bin/**", "**/obj/**", "**/node_modules/**"]);

    /// <summary>True when the relative path matches the include patterns and no exclude pattern.</summary>
    public bool Matches(string relativePath)
    {
        var normalized = relativePath.Replace('\\', '/').TrimStart('/');
        if (normalized.Length == 0 || normalized == ".")
        {
            return _includesRoot;
        }

        return _matcher.Match(normalized).HasMatches;
    }
}
