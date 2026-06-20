using TestConfidenceAgent.Core.Discovery;
using TestConfidenceAgent.Core.Reporting;
using TestConfidenceAgent.Core.Reporting.Models;

namespace TestConfidenceAgent.Tests;

public sealed class MutationAnalyticsTests
{
    private static string WriteReport(string strykerDir, string name, string json)
    {
        Directory.CreateDirectory(strykerDir);
        var path = Path.Combine(strykerDir, $"mutation-report.{name}.json");
        File.WriteAllText(path, json);
        return path;
    }

    private const string Report = """
    {"schemaVersion":"2","thresholds":{"high":80,"low":60},"files":{
      "/repo/src/Calc.cs":{"language":"cs","source":"line1\nline2 here\nline3","mutants":[
        {"id":"1","mutatorName":"Equality mutation","replacement":"!=","status":"Survived","location":{"start":{"line":2,"column":1},"end":{"line":2,"column":3}}},
        {"id":"2","mutatorName":"Block removal mutation","replacement":"{}","status":"Killed","location":{"start":{"line":1,"column":1},"end":{"line":1,"column":2}}},
        {"id":"3","mutatorName":"Equality mutation","replacement":"==","status":"Killed","location":{"start":{"line":3,"column":1},"end":{"line":3,"column":2}}}
      ]}}}
    """;

    private static RepoResult Repo(string slug, string path) => new()
    {
        Slug = slug, RelativePath = path, RepoPath = "/x", Projects = [],
    };

    [Fact]
    public void Loads_and_counts_mutants_per_file()
    {
        var root = TestFactory.NewTempDir();
        var layout = new OutputLayout(root);
        WriteReport(layout.StrykerDirectory("demo"), "Calc", Report);

        var loaded = new MutationAnalytics().LoadRepo(layout, Repo("demo", "demo"));

        Assert.NotNull(loaded);
        var file = Assert.Single(loaded!.Files);
        Assert.Equal(3, file.Mutants.Count);
        Assert.Equal(1, file.Survived);
        Assert.Equal(2, file.Killed);
        Assert.Equal(1, loaded.Survived);
    }

    [Fact]
    public void Summarises_by_mutator_and_finds_hotspots()
    {
        var root = TestFactory.NewTempDir();
        var layout = new OutputLayout(root);
        WriteReport(layout.StrykerDirectory("demo"), "Calc", Report);
        var loaded = new MutationAnalytics().LoadRepo(layout, Repo("demo", "team/demo"))!;

        var summary = new MutationAnalytics().Summarize([loaded]);

        Assert.True(summary.HasData);
        Assert.Equal(3, summary.TotalMutants);
        Assert.Equal(1, summary.TotalSurvived);
        // "Equality" has one survivor and one kill; it must rank first by survivors.
        var top = summary.ByMutator[0];
        Assert.Equal("Equality", top.Name); // " mutation" suffix trimmed
        Assert.Equal(1, top.Survived);
        Assert.Equal(2, top.Total);
        // The file with a survivor is a hotspot, deep-linkable by slug.
        var hot = Assert.Single(summary.Hotspots);
        Assert.Equal("demo", hot.Slug);
        Assert.Equal(1, hot.Survived);
    }

    [Fact]
    public void Returns_null_when_no_reports()
    {
        var root = TestFactory.NewTempDir();
        var layout = new OutputLayout(root);
        Assert.Null(new MutationAnalytics().LoadRepo(layout, Repo("none", "none")));
    }
}
