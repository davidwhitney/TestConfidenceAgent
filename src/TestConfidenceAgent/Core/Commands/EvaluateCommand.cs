using TestConfidenceAgent.Core.Abstractions;
using TestConfidenceAgent.Core.Configuration;
using TestConfidenceAgent.Core.Reporting;
using TestConfidenceAgent.Core.Reporting.Models;
using Microsoft.Extensions.Options;

namespace TestConfidenceAgent.Core.Commands;

/// <summary>
/// The full pipeline: index → baseline tests → instrument → execute mutants → render
/// report. Can be scoped to a subset of repositories with a glob and/or a repo filter,
/// or short-circuited to report-only to regenerate HTML from an existing output dir.
/// Composes the other commands rather than duplicating their logic.
/// </summary>
public sealed class EvaluateCommand(
    RepositoryIndexCommand index,
    DetectAndExecuteTestsCommand tests,
    InstrumentCommand instrument,
    ExecuteMutantsCommand mutants,
    RenderReportCommand render,
    IOptions<AgentOptions> options) : ICommand<EvaluateRequest, RenderReportResult>
{
    private readonly RepositoryIndexCommand _index = index;
    private readonly AgentOptions _options = options.Value;

    public async Task<RenderReportResult> ExecuteAsync(
        EvaluateRequest request,
        IProgressReporter progress,
        CancellationToken cancellationToken = default)
    {
        var layout = new OutputLayout(request.OutputPath);
        layout.EnsureRoot();

        if (request.ReportOnly)
        {
            progress.Step("Report-only mode: skipping scan, tests and instrumentation");
            return await render.ExecuteAsync(
                new RenderReportRequest { OutputPath = request.OutputPath }, progress, cancellationToken);
        }

        var startedUtc = DateTimeOffset.UtcNow.ToString("u");

        // 1. Index.
        var index = await _index.ExecuteAsync(
            new RepositoryIndexRequest
            {
                RootPath = request.RootPath,
                OutputPath = request.OutputPath,
                Scope = request.Scope,
            }, progress, cancellationToken);

        // Persist the run manifest up front so report-only works even if a later stage fails.
        layout.WriteJson(layout.ManifestFile, new RunManifest
        {
            RootPath = Path.GetFullPath(request.RootPath),
            OutputPath = layout.Root,
            StartedUtc = startedUtc,
            RepositoryCount = index.Count,
        });

        // 2. Baseline tests on the real working tree. The baseline determines which suites are
        //    green (and so drive mutation); it must run on the actual checkout because a fresh
        //    worktree lacks uncommitted/generated files some tests depend on.
        await tests.ExecuteAsync(new DetectAndExecuteTestsRequest
        {
            RootPath = request.RootPath,
            OutputPath = request.OutputPath,
            Scope = request.Scope,
            RepoFilter = request.RepoFilter,
            Resume = request.Resume,
        }, progress, cancellationToken);

        // 3. Instrument: isolated worktree + deterministic Stryker scaffold (+coverlet injection),
        //    and a best-effort coverage pass when the baseline produced none.
        await instrument.ExecuteAsync(new InstrumentRequest
        {
            RootPath = request.RootPath,
            OutputPath = request.OutputPath,
            Scope = request.Scope,
            RepoFilter = request.RepoFilter,
            Resume = request.Resume,
        }, progress, cancellationToken);

        // 4. Execute mutants.
        await mutants.ExecuteAsync(new ExecuteMutantsRequest
        {
            RootPath = request.RootPath,
            OutputPath = request.OutputPath,
            Scope = request.Scope,
            RepoFilter = request.RepoFilter,
            Resume = request.Resume,
        }, progress, cancellationToken);

        // Stamp completion.
        var manifest = layout.ReadJson<RunManifest>(layout.ManifestFile);
        if (manifest is not null)
        {
            layout.WriteJson(layout.ManifestFile, manifest with { CompletedUtc = DateTimeOffset.UtcNow.ToString("u") });
        }

        // 5. Render the report.
        return await render.ExecuteAsync(
            new RenderReportRequest { OutputPath = request.OutputPath }, progress, cancellationToken);
    }
}
