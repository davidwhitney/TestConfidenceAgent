namespace TestConfidenceAgent.Core.Discovery;

/// <summary>
/// Walks a directory tree to find git repositories (directories containing a
/// <c>.git</c> entry) n-levels deep, classifying the projects within each.
/// Pruning rules avoid descending into build output, dependency folders, and
/// nested repositories.
/// </summary>
public sealed class RepositoryScanner(ProjectDetector projectDetector)
{
    private static readonly string[] PrunedDirectoryNames =
        ["bin", "obj", "node_modules", ".vs", ".idea", "StrykerOutput", "tca-output"];

    /// <summary>
    /// Scan <paramref name="rootPath"/> recursively for git repositories, returning those
    /// whose relative path is in <paramref name="scope"/>. Nested repositories are reported
    /// independently; the scanner does not descend past a repository's pruned folders.
    /// </summary>
    public IReadOnlyList<DiscoveredRepository> Scan(string rootPath, GlobScope? scope = null)
    {
        scope ??= GlobScope.Default;
        var root = Path.GetFullPath(rootPath);
        if (!Directory.Exists(root))
        {
            throw new DirectoryNotFoundException($"Scan root does not exist: {root}");
        }

        var repositories = new List<DiscoveredRepository>();
        var repoPaths = new List<string>();
        CollectRepositories(root, repoPaths);

        foreach (var repoPath in repoPaths.OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            var relative = NormalizeRelative(Path.GetRelativePath(root, repoPath));
            if (!scope.Matches(relative))
            {
                continue;
            }

            var projects = projectDetector.Detect(repoPath);
            repositories.Add(new DiscoveredRepository
            {
                Path = repoPath,
                RelativePath = relative,
                Slug = Slugify(relative),
                Projects = projects,
            });
        }

        return repositories;
    }

    private static void CollectRepositories(string directory, List<string> found)
    {
        if (IsGitRepository(directory))
        {
            found.Add(directory);
            // Still descend to find nested repositories, but skip pruned folders below.
        }

        IEnumerable<string> subdirectories;
        try
        {
            subdirectories = Directory.EnumerateDirectories(directory);
        }
        catch (UnauthorizedAccessException)
        {
            return;
        }

        foreach (var subdirectory in subdirectories)
        {
            var name = Path.GetFileName(subdirectory);
            if (name.Equals(".git", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (PrunedDirectoryNames.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }

            CollectRepositories(subdirectory, found);
        }
    }

    /// <summary>A repository has a <c>.git</c> directory (normal clone) or file (worktree/submodule).</summary>
    private static bool IsGitRepository(string directory)
    {
        var gitPath = Path.Combine(directory, ".git");
        return Directory.Exists(gitPath) || File.Exists(gitPath);
    }

    private static string NormalizeRelative(string relative)
    {
        var normalized = relative.Replace('\\', '/');
        return normalized == "." ? "." : normalized.TrimStart('/');
    }

    /// <summary>Turn a relative path into a filesystem-safe slug for output subfolders.</summary>
    public static string Slugify(string relativePath)
    {
        if (relativePath is "." or "")
        {
            return "root";
        }

        var slug = relativePath
            .Replace('\\', '/')
            .Replace('/', '_')
            .Replace(' ', '-');

        foreach (var invalid in Path.GetInvalidFileNameChars())
        {
            slug = slug.Replace(invalid, '-');
        }

        return slug;
    }
}
