using TestConfidenceAgent.Core.Abstractions;
using TestConfidenceAgent.Core.Reporting;

namespace TestConfidenceAgent.Core.Commands;

/// <summary>The outcome of rendering: where the HTML landed and the headline score.</summary>
public sealed record RenderReportResult
{
    public required string ReportPath { get; init; }
    public required double MutationScore { get; init; }
    public required int RepositoryCount { get; init; }
}

/// <summary>
/// Materialises the HTML report by rolling up the existing output directory. Runs
/// without any scanning, test execution or LLM, so it can be invoked standalone to
/// iterate on the report after a long run.
/// </summary>
public sealed class RenderReportCommand(
    ReportAggregator aggregator,
    HtmlReportRenderer renderer,
    MutationExplorerRenderer explorerRenderer,
    MutationAnalytics analytics,
    MutantViewRenderer mutantViewRenderer) : ICommand<RenderReportRequest, RenderReportResult>
{
    public Task<RenderReportResult> ExecuteAsync(
        RenderReportRequest request,
        IProgressReporter progress,
        CancellationToken cancellationToken = default)
    {
        var layout = new OutputLayout(request.OutputPath);
        progress.Step($"Rendering report from {layout.Root}");

        var report = aggregator.Aggregate(request.OutputPath);

        // Build the official merged mutation-testing-elements explorers (mutants.html).
        var explorerSlugs = explorerRenderer.GenerateAll(layout, report);

        // Load the collected mutants once, then render our custom per-repo view (mutants-view.html)
        // and roll them up into the estate-level analytics. All from collected files — no re-runs.
        var repoMutants = new List<RepoMutants>();
        var customViewSlugs = new HashSet<string>();
        foreach (var repo in report.Repositories)
        {
            var mutants = analytics.LoadRepo(layout, repo);
            if (mutants is null || mutants.Total == 0)
            {
                continue;
            }
            repoMutants.Add(mutants);
            File.WriteAllText(
                Path.Combine(layout.StrykerDirectory(repo.Slug), "mutants-view.html"),
                mutantViewRenderer.Render(mutants));
            customViewSlugs.Add(repo.Slug);
        }

        var mutantSummary = analytics.Summarize(repoMutants);
        if (customViewSlugs.Count > 0)
        {
            progress.Info($"Built {explorerSlugs.Count} Stryker explorer(s) + {customViewSlugs.Count} custom mutant view(s)");
        }

        var html = renderer.Render(report, new ReportExtras
        {
            ExplorerSlugs = explorerSlugs,
            CustomViewSlugs = customViewSlugs,
            MutantSummary = mutantSummary,
        });

        Directory.CreateDirectory(layout.ReportDirectory);
        File.WriteAllText(layout.ReportFile, html);

        progress.Success(
            $"Report written → {layout.ReportFile} " +
            $"({report.Repositories.Count} repos, {report.Totals.Score}% mutation score)");

        return Task.FromResult(new RenderReportResult
        {
            ReportPath = layout.ReportFile,
            MutationScore = report.Totals.Score,
            RepositoryCount = report.Repositories.Count,
        });
    }
}
