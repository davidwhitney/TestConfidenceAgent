using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TestConfidenceAgent.Core.Commands;
using TestConfidenceAgent.Core.Configuration;
using TestConfidenceAgent.Core.Discovery;
using TestConfidenceAgent.Core.Process;
using TestConfidenceAgent.Core.Reporting;
using TestConfidenceAgent.Core.Stryker;
using TestConfidenceAgent.Core.Testing;
using TestConfidenceAgent.Core.Worktree;

namespace TestConfidenceAgent;

/// <summary>
/// Registers all TestConfidenceAgent services into a <see cref="IServiceCollection"/>
/// using the standard options + DI patterns. Used by the host in <c>Program.cs</c> and
/// by the component tests (which swap in fakes).
/// </summary>
public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddTestConfidenceAgent(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<AgentOptions>(configuration.GetSection(AgentOptions.SectionName));

        // Infrastructure.
        services.AddSingleton<IProcessRunner, ProcessRunner>();

        // Discovery.
        services.AddSingleton<ProjectDetector>();
        services.AddSingleton<RepositoryScanner>();
        services.AddSingleton<RepositoryLocator>();

        // Testing.
        services.AddSingleton<ITestRunner, DotnetTestRunner>();
        services.AddSingleton<ITestRunner, JsTestRunner>();
        services.AddSingleton<TestRunnerSelector>();
        services.AddSingleton<CoverletInjector>();

        // Worktree + Stryker.
        services.AddSingleton<GitWorktreeManager>();
        services.AddSingleton<StrykerRunner>();
        services.AddSingleton<StrykerReportParser>();

        // Reporting.
        services.AddSingleton<ReportAggregator>();
        services.AddSingleton<HtmlReportRenderer>();
        services.AddSingleton<MutationExplorerRenderer>();
        services.AddSingleton<MutationAnalytics>();
        services.AddSingleton<MutantViewRenderer>();

        // Commands (command pattern).
        services.AddSingleton<RepositoryIndexCommand>();
        services.AddSingleton<DetectAndExecuteTestsCommand>();
        services.AddSingleton<InstrumentCommand>();
        services.AddSingleton<ExecuteMutantsCommand>();
        services.AddSingleton<RenderReportCommand>();
        services.AddSingleton<EvaluateCommand>();

        return services;
    }
}
