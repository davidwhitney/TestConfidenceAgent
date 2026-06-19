using TestConfidenceAgent.Core.Discovery;
using TestConfidenceAgent.Core.Reporting.Models;

namespace TestConfidenceAgent.Core.Reporting;

/// <summary>Aggregated view of an entire run, ready for rendering.</summary>
public sealed record RunReport
{
    public required RunManifest? Manifest { get; init; }
    public required IReadOnlyList<RepoResult> Repositories { get; init; }

    public int TotalProjects => Repositories.Sum(r => r.Projects.Count);

    public MutationCounts Totals
    {
        get
        {
            var all = Repositories
                .SelectMany(r => r.Projects)
                .Select(p => p.Mutation?.Counts)
                .Where(c => c is not null)
                .ToList();

            return new MutationCounts
            {
                Killed = all.Sum(c => c!.Killed),
                Survived = all.Sum(c => c!.Survived),
                Timeout = all.Sum(c => c!.Timeout),
                NoCoverage = all.Sum(c => c!.NoCoverage),
                CompileErrors = all.Sum(c => c!.CompileErrors),
                Ignored = all.Sum(c => c!.Ignored),
            };
        }
    }
}

/// <summary>
/// Reads an existing output directory (per-repo <c>repo-result.json</c> files plus the
/// run manifest) and rolls it up into a <see cref="RunReport"/>. This is what powers
/// the report-only mode: it needs no scanning, tests, or LLM.
/// </summary>
public sealed class ReportAggregator
{
    public RunReport Aggregate(string outputPath)
    {
        var layout = new OutputLayout(outputPath);
        var manifest = layout.ReadJson<RunManifest>(layout.ManifestFile);

        var repositories = new List<RepoResult>();
        if (Directory.Exists(layout.ReposDirectory))
        {
            foreach (var repoDir in Directory.EnumerateDirectories(layout.ReposDirectory).OrderBy(d => d))
            {
                var resultFile = Path.Combine(repoDir, "repo-result.json");
                var repoResult = layout.ReadJson<RepoResult>(resultFile);
                if (repoResult is null)
                {
                    continue;
                }

                // .NET-focused report: drop non-.NET projects and any repo left with nothing to show.
                var dotnet = repoResult.Projects.Where(p => p.Kind == ProjectKind.DotNet).ToList();
                if (dotnet.Count == 0)
                {
                    continue;
                }

                repositories.Add(repoResult with { Projects = dotnet });
            }
        }

        return new RunReport { Manifest = manifest, Repositories = repositories };
    }
}
