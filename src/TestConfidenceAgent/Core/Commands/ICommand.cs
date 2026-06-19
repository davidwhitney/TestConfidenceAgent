using TestConfidenceAgent.Core.Abstractions;

namespace TestConfidenceAgent.Core.Commands;

/// <summary>
/// A unit of work in the command pattern. Each command is fully decoupled from the
/// CLI layer and is independently invokable and unit-testable. The CLI layer maps a
/// parsed <c>CommandSettings</c> onto a request and renders the result.
/// </summary>
/// <typeparam name="TRequest">The command's input.</typeparam>
/// <typeparam name="TResult">The command's output.</typeparam>
public interface ICommand<in TRequest, TResult>
{
    Task<TResult> ExecuteAsync(
        TRequest request,
        IProgressReporter progress,
        CancellationToken cancellationToken = default);
}
