using System.ComponentModel;
using Microsoft.Extensions.Options;
using Spectre.Console;
using Spectre.Console.Cli;
using TestConfidenceAgent.Cli.Settings;
using TestConfidenceAgent.Core.Commands;
using TestConfidenceAgent.Core.Configuration;

namespace TestConfidenceAgent.Cli.Commands;

/// <summary>Settings for the full evaluate pipeline, adding a report-only switch.</summary>
public sealed class EvaluateSettings : PipelineSettings
{
    [CommandOption("--report-only")]
    [Description("Skip scanning, testing and instrumentation; only re-render the HTML report from existing output.")]
    public bool ReportOnly { get; init; }
}

/// <summary>CLI wrapper for <see cref="EvaluateCommand"/>: the full index→test→instrument→mutate→report pipeline.</summary>
public sealed class EvaluateCliCommand(EvaluateCommand command, IAnsiConsole console, IOptions<AgentOptions> options) : AsyncCommand<EvaluateSettings>
{
    private readonly AgentOptions _options = options.Value;

    protected override async Task<int> ExecuteAsync(CommandContext context, EvaluateSettings settings, CancellationToken cancellationToken)
    {
        settings.ApplyParallelism(_options);
        var progress = new AnsiProgressReporter(console);

        var result = await command.ExecuteAsync(new EvaluateRequest
        {
            RootPath = settings.ResolveRoot(_options),
            OutputPath = settings.ResolveOutput(_options),
            Scope = settings.ResolveScope(_options),
            RepoFilter = settings.Repo,
            Resume = settings.Resume,
            ReportOnly = settings.ReportOnly,
        }, progress, cancellationToken);

        console.MarkupLineInterpolated(
            $"[green]Done.[/] {result.RepositoryCount} repos · {result.MutationScore}% mutation score · {result.ReportPath}");
        return 0;
    }
}
