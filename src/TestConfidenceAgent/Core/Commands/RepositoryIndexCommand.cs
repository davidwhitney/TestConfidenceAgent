using TestConfidenceAgent.Core.Abstractions;
using TestConfidenceAgent.Core.Discovery;
using TestConfidenceAgent.Core.Reporting;

namespace TestConfidenceAgent.Core.Commands;

/// <summary>Serializable index entry describing a discovered repository.</summary>
public sealed record RepositoryIndexEntry
{
    public required string Slug { get; init; }
    public required string RelativePath { get; init; }
    public required string Path { get; init; }
    public required IReadOnlyList<DetectedProject> Projects { get; init; }
}

/// <summary>The persisted result of an indexing run.</summary>
public sealed record RepositoryIndex
{
    public required string RootPath { get; init; }
    public required IReadOnlyList<RepositoryIndexEntry> Repositories { get; init; }
    public int Count => Repositories.Count;
}

/// <summary>
/// Scans the root directory for git repositories and the instrumentable projects
/// within them, writing the result to <c>index.json</c>. This is the first stage of
/// the pipeline and is fully deterministic.
/// </summary>
public sealed class RepositoryIndexCommand(RepositoryScanner scanner) : ICommand<RepositoryIndexRequest, RepositoryIndex>
{
    public Task<RepositoryIndex> ExecuteAsync(
        RepositoryIndexRequest request,
        IProgressReporter progress,
        CancellationToken cancellationToken = default)
    {
        progress.Step($"Scanning '{request.RootPath}' for git repositories");

        var repositories = scanner.Scan(request.RootPath, request.Scope);

        var entries = repositories
            .Select(r => new RepositoryIndexEntry
            {
                Slug = r.Slug,
                RelativePath = r.RelativePath,
                Path = r.Path,
                Projects = r.Projects,
            })
            .ToList();

        foreach (var repo in repositories)
        {
            var summary = repo.Projects.Count == 0
                ? "no instrumentable projects"
                : string.Join(", ", repo.Projects.Select(p => $"{p.Kind}/{p.TestFramework}"));
            progress.Info($"{repo.RelativePath} ({summary})");
        }

        var index = new RepositoryIndex
        {
            RootPath = Path.GetFullPath(request.RootPath),
            Repositories = entries,
        };

        var layout = new OutputLayout(request.OutputPath);
        layout.EnsureRoot();
        layout.WriteJson(layout.IndexFile, index);

        progress.Success($"Found {index.Count} repositor{(index.Count == 1 ? "y" : "ies")} → {layout.IndexFile}");
        return Task.FromResult(index);
    }
}
