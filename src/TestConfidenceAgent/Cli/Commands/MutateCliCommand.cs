using Microsoft.Extensions.Options;
using Spectre.Console;
using Spectre.Console.Cli;
using TestConfidenceAgent.Cli.Settings;
using TestConfidenceAgent.Core.Commands;
using TestConfidenceAgent.Core.Configuration;

namespace TestConfidenceAgent.Cli.Commands;

/// <summary>CLI wrapper for <see cref="ExecuteMutantsCommand"/>: runs Stryker mutants and collects results.</summary>
public sealed class MutateCliCommand(ExecuteMutantsCommand command, IAnsiConsole console, IOptions<AgentOptions> options) : AsyncCommand<PipelineSettings>
{
    private readonly AgentOptions _options = options.Value;

    protected override async Task<int> ExecuteAsync(CommandContext context, PipelineSettings settings, CancellationToken cancellationToken)
    {
        settings.ApplyParallelism(_options);
        var progress = new AnsiProgressReporter(console);
        await command.ExecuteAsync(new ExecuteMutantsRequest
        {
            RootPath = settings.ResolveRoot(_options),
            OutputPath = settings.ResolveOutput(_options),
            Scope = settings.ResolveScope(_options),
            RepoFilter = settings.Repo,
            Resume = settings.Resume,
        }, progress, cancellationToken);
        return 0;
    }
}
