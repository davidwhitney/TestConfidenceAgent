using System.Collections.Concurrent;
using TestConfidenceAgent.Core.Discovery;
using TestConfidenceAgent.Core.Reporting.Models;

namespace TestConfidenceAgent.Core.Commands;

/// <summary>
/// Processes repositories concurrently. Each repository is independent (its own git worktree
/// and per-slug output folder), so the only shared state is the progress reporter (which is
/// thread-safe) and the NuGet cache (which locks internally) — making repo-level the natural,
/// safe unit of parallelism. Results are returned in a stable order regardless of completion order.
/// </summary>
internal static class ParallelRepos
{
    public static async Task<IReadOnlyList<RepoResult>> RunAsync(
        IReadOnlyList<DiscoveredRepository> repositories,
        int maxParallelism,
        Func<DiscoveredRepository, CancellationToken, Task<RepoResult>> processRepo,
        CancellationToken cancellationToken)
    {
        var results = new ConcurrentBag<RepoResult>();

        await Parallel.ForEachAsync(
            repositories,
            new ParallelOptions
            {
                MaxDegreeOfParallelism = Math.Max(1, maxParallelism),
                CancellationToken = cancellationToken,
            },
            async (repo, ct) => results.Add(await processRepo(repo, ct)));

        return results
            .OrderBy(r => r.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
