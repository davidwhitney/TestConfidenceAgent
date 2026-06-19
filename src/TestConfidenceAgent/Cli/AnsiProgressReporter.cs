using Spectre.Console;
using TestConfidenceAgent.Core.Abstractions;

namespace TestConfidenceAgent.Cli;

/// <summary>
/// <see cref="IProgressReporter"/> that renders to the console with Spectre.Console,
/// giving readable, colourised output for long-running operations.
/// </summary>
public sealed class AnsiProgressReporter(IAnsiConsole console) : IProgressReporter
{
    private readonly Lock _gate = new();

    // Writes are serialised so output from repositories processed in parallel stays line-atomic.
    public void Step(string message)
    {
        lock (_gate) console.MarkupLineInterpolated($"[bold blue]▶[/] {message}");
    }

    public void Info(string message)
    {
        lock (_gate) console.MarkupLineInterpolated($"  [grey]{message}[/]");
    }

    public void Success(string message)
    {
        lock (_gate) console.MarkupLineInterpolated($"  [green]✓[/] {message}");
    }

    public void Warn(string message)
    {
        lock (_gate) console.MarkupLineInterpolated($"  [yellow]![/] {message}");
    }

    public void Error(string message)
    {
        lock (_gate) console.MarkupLineInterpolated($"  [red]✗[/] {message}");
    }
}
