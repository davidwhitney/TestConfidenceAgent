using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Spectre.Console;
using Spectre.Console.Cli;
using TestConfidenceAgent;
using TestConfidenceAgent.Cli;
using TestConfidenceAgent.Cli.Commands;

// Build configuration: appsettings.json + environment variables (prefix TCA_).
var configuration = new ConfigurationBuilder()
    .SetBasePath(AppContext.BaseDirectory)
    .AddJsonFile("appsettings.json", optional: true)
    .AddEnvironmentVariables("TCA_")
    .Build();

// Register all services into a collection, then bridge it to Spectre.Console.Cli.
var services = new ServiceCollection();
services.AddSingleton<IAnsiConsole>(AnsiConsole.Console);
services.AddTestConfidenceAgent(configuration);

var app = new CommandApp(new TypeRegistrar(services));
app.Configure(config =>
{
    config.SetApplicationName("TestConfidenceAgent");
    config.UseStrictParsing();

    config.AddCommand<EvaluateCliCommand>("evaluate")
        .WithDescription("Run the full pipeline: index, baseline tests, instrument, execute mutants, render report.")
        .WithExample("evaluate", "./repos", "--strategy", "foundry-local")
        .WithExample("evaluate", "--report-only", "-o", "./tca-output");

    config.AddCommand<IndexCliCommand>("index")
        .WithDescription("Scan the root for git repositories and list detected .NET / TypeScript projects.")
        .WithExample("index", "./repos", "--glob", "team-*/**");

    config.AddCommand<TestCliCommand>("test")
        .WithDescription("Detect and run baseline tests, collecting standard test reports.")
        .WithExample("test", "./repos", "--repo", "my-service");

    config.AddCommand<InstrumentCliCommand>("instrument")
        .WithDescription("Create a worktree and deterministically scaffold Stryker (LLM only for unique cases).")
        .WithExample("instrument", "./repos", "--repo", "my-service");

    config.AddCommand<MutateCliCommand>("mutate")
        .WithDescription("Run Stryker mutation testing against instrumented worktrees and collect results.")
        .WithExample("mutate", "./repos", "--repo", "my-service");

    config.AddCommand<ReportCliCommand>("report")
        .WithDescription("Render the HTML report from an existing output directory (no scan/test/LLM).")
        .WithExample("report", "./tca-output");
});

return await app.RunAsync(args);
