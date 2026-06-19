namespace TestConfidenceAgent.Core.Discovery;

/// <summary>
/// Resolves the set of repositories a stage should act on: scans the root within a
/// glob scope, then optionally narrows to a single repository by slug or relative path.
/// </summary>
public sealed class RepositoryLocator(RepositoryScanner scanner)
{
    public IReadOnlyList<DiscoveredRepository> Resolve(string rootPath, GlobScope scope, string? repoFilter)
    {
        var repositories = scanner.Scan(rootPath, scope);

        if (string.IsNullOrWhiteSpace(repoFilter))
        {
            return repositories;
        }

        var normalized = repoFilter.Replace('\\', '/').Trim();
        return repositories
            .Where(r =>
                r.Slug.Equals(repoFilter, StringComparison.OrdinalIgnoreCase) ||
                r.RelativePath.Equals(normalized, StringComparison.OrdinalIgnoreCase) ||
                r.RelativePath.EndsWith(normalized, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }
}
