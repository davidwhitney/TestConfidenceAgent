using TestConfidenceAgent.Core.Discovery;

namespace TestConfidenceAgent.Core.Testing;

/// <summary>Selects the appropriate <see cref="ITestRunner"/> for a detected project.</summary>
public sealed class TestRunnerSelector(IEnumerable<ITestRunner> runners)
{
    private readonly IReadOnlyList<ITestRunner> _runners = runners.ToList();

    /// <summary>Returns the first runner that can handle the project, or null if none applies.</summary>
    public ITestRunner? Select(DetectedProject project) =>
        _runners.FirstOrDefault(r => r.CanRun(project));
}
