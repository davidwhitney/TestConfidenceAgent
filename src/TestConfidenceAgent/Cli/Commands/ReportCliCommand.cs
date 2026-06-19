using System.ComponentModel;
using Microsoft.Extensions.Options;
using Spectre.Console;
using Spectre.Console.Cli;
using TestConfidenceAgent.Core.Commands;
using TestConfidenceAgent.Core.Configuration;

namespace TestConfidenceAgent.Cli.Commands;

/// <summary>Settings for the report command: render HTML from an existing output directory.</summary>
public sealed class ReportSettings : CommandSettings
{
    [CommandArgument(0, "[output]")]
    [Description("Existing output directory to render the HTML report from. Defaults to the configured output dir.")]
    public string? Output { get; init; }
}

/// <summary>
/// CLI wrapper for <see cref="RenderReportCommand"/>. This is the report-only override:
/// it materialises the HTML report from an existing output directory with no scanning,
/// testing or LLM, so you can iterate on the report after a long run.
/// </summary>
public sealed class ReportCliCommand(RenderReportCommand command, IAnsiConsole console, IOptions<AgentOptions> options) : AsyncCommand<ReportSettings>
{
    private readonly AgentOptions _options = options.Value;

    protected override async Task<int> ExecuteAsync(CommandContext context, ReportSettings settings, CancellationToken cancellationToken)
    {
        var progress = new AnsiProgressReporter(console);
        var outputPath = Path.GetFullPath(settings.Output ?? _options.OutputPath);

        var result = await command.ExecuteAsync(new RenderReportRequest { OutputPath = outputPath }, progress, cancellationToken);
        console.MarkupLineInterpolated($"[green]Report:[/] {result.ReportPath}");
        return 0;
    }
}
