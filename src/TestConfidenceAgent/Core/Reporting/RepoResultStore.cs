using TestConfidenceAgent.Core.Discovery;
using TestConfidenceAgent.Core.Reporting.Models;

namespace TestConfidenceAgent.Core.Reporting;

/// <summary>
/// Reads and writes the per-repository <c>repo-result.json</c>, merging each stage's
/// contribution. Stages run as independent commands, so each one loads the existing
/// result, upserts its project entries, and persists the merged document.
/// </summary>
public sealed class RepoResultStore(OutputLayout layout)
{
    public RepoResult Load(DiscoveredRepository repo) =>
        layout.ReadJson<RepoResult>(layout.RepoResultFile(repo.Slug))
        ?? new RepoResult
        {
            Slug = repo.Slug,
            RelativePath = repo.RelativePath,
            RepoPath = repo.Path,
            Projects = repo.Projects
                .Select(p => new ProjectResult { Name = p.Name, Kind = p.Kind, Path = p.Path })
                .ToList(),
        };

    public RepoResult Load(string slug) =>
        layout.ReadJson<RepoResult>(layout.RepoResultFile(slug))
        ?? throw new InvalidOperationException($"No repo-result.json for slug '{slug}'.");

    public void Save(RepoResult result) =>
        layout.WriteJson(layout.RepoResultFile(result.Slug), result);

    /// <summary>Upsert a single project's stage data using a transform on the existing entry.</summary>
    public RepoResult Upsert(RepoResult result, DetectedProject project, Func<ProjectResult, ProjectResult> update)
    {
        var projects = result.Projects.ToList();
        var index = projects.FindIndex(p =>
            p.Path == project.Path && p.Kind == project.Kind);

        var existing = index >= 0
            ? projects[index]
            : new ProjectResult { Name = project.Name, Kind = project.Kind, Path = project.Path };

        var updated = update(existing);

        if (index >= 0)
        {
            projects[index] = updated;
        }
        else
        {
            projects.Add(updated);
        }

        return result with { Projects = projects };
    }
}
