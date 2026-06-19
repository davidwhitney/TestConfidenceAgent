using Microsoft.Extensions.Options;
using TestConfidenceAgent.Core.Abstractions;
using TestConfidenceAgent.Core.Configuration;
using TestConfidenceAgent.Core.Process;

namespace TestConfidenceAgent.Tests;

/// <summary>A progress reporter that records messages instead of writing to a console.</summary>
public sealed class RecordingProgressReporter : IProgressReporter
{
    public List<string> Messages { get; } = [];
    public void Step(string message) => Messages.Add($"step:{message}");
    public void Info(string message) => Messages.Add($"info:{message}");
    public void Success(string message) => Messages.Add($"ok:{message}");
    public void Warn(string message) => Messages.Add($"warn:{message}");
    public void Error(string message) => Messages.Add($"err:{message}");
}

/// <summary>
/// Scriptable <see cref="IProcessRunner"/> for tests. A handler maps a request to a
/// result and may write report files to simulate a real tool's side effects.
/// </summary>
public sealed class FakeProcessRunner(Func<ProcessRequest, ProcessResult>? handler = null) : IProcessRunner
{
    private readonly Func<ProcessRequest, ProcessResult> _handler = handler ?? (_ => Ok());
    public List<ProcessRequest> Invocations { get; } = [];

    public Task<ProcessResult> RunAsync(
        ProcessRequest request, Action<string>? onOutput = null, CancellationToken cancellationToken = default)
    {
        Invocations.Add(request);
        return Task.FromResult(_handler(request));
    }

    public static ProcessResult Ok(string stdout = "") => new()
    {
        ExitCode = 0,
        StandardOutput = stdout,
        StandardError = string.Empty,
        Duration = TimeSpan.FromMilliseconds(1),
    };

    public static ProcessResult Fail(int code = 1, string stderr = "error") => new()
    {
        ExitCode = code,
        StandardOutput = string.Empty,
        StandardError = stderr,
        Duration = TimeSpan.FromMilliseconds(1),
    };
}

/// <summary>Helpers for building options and temporary directories in tests.</summary>
public static class TestFactory
{
    public static IOptions<AgentOptions> Options(Action<AgentOptions>? configure = null)
    {
        var options = new AgentOptions { ProcessTimeout = TimeSpan.FromSeconds(5) };
        configure?.Invoke(options);
        return Microsoft.Extensions.Options.Options.Create(options);
    }

    public static string NewTempDir()
    {
        var path = Path.Combine(Path.GetTempPath(), "tca-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}
