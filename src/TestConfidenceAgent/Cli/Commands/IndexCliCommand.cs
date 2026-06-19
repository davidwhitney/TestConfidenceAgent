using Microsoft.Extensions.Options;
using Spectre.Console;
using Spectre.Console.Cli;
using TestConfidenceAgent.Cli.Settings;
using TestConfidenceAgent.Core.Commands;
using TestConfidenceAgent.Core.Configuration;

namespace TestConfidenceAgent.Cli.Commands;

/// <summary>CLI wrapper for <see cref="RepositoryIndexCommand"/>: lists detected repositories.</summary>
public sealed class IndexCliCommand(RepositoryIndexCommand command, IAnsiConsole console, IOptions<AgentOptions> options) : AsyncCommand<BaseSettings>
{
    private readonly RepositoryIndexCommand _command = command;
    private readonly IAnsiConsole _console = console;
    private readonly AgentOptions _options = options.Value;

    protected override async Task<int> ExecuteAsync(CommandContext context, BaseSettings settings, CancellationToken cancellationToken)
    {
        var progress = new AnsiProgressReporter(_console);
        var index = await _command.ExecuteAsync(new RepositoryIndexRequest
        {
            RootPath = settings.ResolveRoot(_options),
            OutputPath = settings.ResolveOutput(_options),
            Scope = settings.ResolveScope(_options),
        }, progress, cancellationToken);

        var table = new Table().Border(TableBorder.Rounded);
        table.AddColumns("Repository", "Slug", "Projects");
        foreach (var repo in index.Repositories)
        {
            var projects = repo.Projects.Count == 0
                ? "[grey]none[/]"
                : string.Join(", ", repo.Projects.Select(p => $"{p.Kind}/{p.TestFramework}"));
            table.AddRow(Markup.Escape(repo.RelativePath), Markup.Escape(repo.Slug), projects);
        }

        _console.Write(table);
        return 0;
    }
}
