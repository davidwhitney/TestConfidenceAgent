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
public sealed class RenderReportCommand(ReportAggregator aggregator, HtmlReportRenderer renderer) : ICommand<RenderReportRequest, RenderReportResult>
{
    public Task<RenderReportResult> ExecuteAsync(
        RenderReportRequest request,
        IProgressReporter progress,
        CancellationToken cancellationToken = default)
    {
        var layout = new OutputLayout(request.OutputPath);
        progress.Step($"Rendering report from {layout.Root}");

        var report = aggregator.Aggregate(request.OutputPath);
        var html = renderer.Render(report);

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
