using TestConfidenceAgent.Core.Abstractions;
using TestConfidenceAgent.Core.Process;

namespace TestConfidenceAgent.Core.Worktree;

/// <summary>A created git worktree and how to dispose of it.</summary>
public sealed record WorktreeHandle
{
    public required string Path { get; init; }
    public required string SourceRepository { get; init; }
    public required bool Created { get; init; }
}

/// <summary>
/// Creates and removes git worktrees so mutation instrumentation happens on an
/// isolated checkout, leaving the developer's working tree untouched. Worktrees are
/// created under the run's output directory and removed afterwards unless retention
/// is requested.
/// </summary>
public sealed class GitWorktreeManager(IProcessRunner processRunner)
{

    /// <summary>
    /// Create a detached worktree of <paramref name="repoPath"/> at <paramref name="worktreePath"/>.
    /// If git worktree creation fails (e.g. not a clean repo), returns a handle with
    /// <see cref="WorktreeHandle.Created"/> = false so callers can fall back to in-place work.
    /// </summary>
    public async Task<WorktreeHandle> CreateAsync(
        string repoPath,
        string worktreePath,
        IProgressReporter progress,
        CancellationToken cancellationToken = default)
    {
        if (Directory.Exists(worktreePath))
        {
            await RemoveAsync(repoPath, worktreePath, progress, cancellationToken);
        }

        Directory.CreateDirectory(Path.GetDirectoryName(worktreePath)!);

        progress.Info($"git worktree add {worktreePath}");
        var result = await processRunner.RunAsync(new ProcessRequest
        {
            FileName = "git",
            Arguments = ["worktree", "add", "--detach", worktreePath, "HEAD"],
            WorkingDirectory = repoPath,
            Timeout = TimeSpan.FromMinutes(5),
        }, line => progress.Info(line), cancellationToken);

        if (!result.Success)
        {
            progress.Warn($"Worktree creation failed ({result.ExitCode}); will operate in place. {result.StandardError.Trim()}");
            return new WorktreeHandle { Path = repoPath, SourceRepository = repoPath, Created = false };
        }

        return new WorktreeHandle { Path = worktreePath, SourceRepository = repoPath, Created = true };
    }

    /// <summary>Remove a previously created worktree (and prune git's bookkeeping).</summary>
    public async Task RemoveAsync(
        string repoPath,
        string worktreePath,
        IProgressReporter progress,
        CancellationToken cancellationToken = default)
    {
        progress.Info($"git worktree remove {worktreePath}");
        await processRunner.RunAsync(new ProcessRequest
        {
            FileName = "git",
            Arguments = ["worktree", "remove", "--force", worktreePath],
            WorkingDirectory = repoPath,
            Timeout = TimeSpan.FromMinutes(5),
        }, _ => { }, cancellationToken);

        // Prune in case the directory was already gone.
        await processRunner.RunAsync(new ProcessRequest
        {
            FileName = "git",
            Arguments = ["worktree", "prune"],
            WorkingDirectory = repoPath,
            Timeout = TimeSpan.FromMinutes(1),
        }, _ => { }, cancellationToken);

        if (Directory.Exists(worktreePath))
        {
            try
            {
                Directory.Delete(worktreePath, recursive: true);
            }
            catch (IOException)
            {
                // Leave it for manual cleanup if the OS holds a handle.
            }
        }
    }
}
