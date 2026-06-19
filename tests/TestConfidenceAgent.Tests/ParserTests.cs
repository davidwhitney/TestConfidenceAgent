using TestConfidenceAgent.Core.Reporting;

namespace TestConfidenceAgent.Tests;

public sealed class TrxParserTests
{
    [Fact]
    public void Parses_counters()
    {
        var dir = TestFactory.NewTempDir();
        var path = Path.Combine(dir, "r.trx");
        File.WriteAllText(path,
            """
            <?xml version="1.0" encoding="UTF-8"?>
            <TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
              <ResultSummary outcome="Completed">
                <Counters total="10" executed="9" passed="8" failed="1" />
              </ResultSummary>
            </TestRun>
            """);

        var counts = TrxParser.Parse(path);

        Assert.Equal(10, counts.Total);
        Assert.Equal(8, counts.Passed);
        Assert.Equal(1, counts.Failed);
        Assert.Equal(1, counts.Skipped);
    }
}

public sealed class JsTestReportParserTests
{
    [Fact]
    public void Parses_jest_vitest_shape()
    {
        var dir = TestFactory.NewTempDir();
        var path = Path.Combine(dir, "r.json");
        File.WriteAllText(path, """{"numTotalTests":12,"numPassedTests":11,"numFailedTests":1,"numPendingTests":0}""");

        var counts = JsTestReportParser.Parse(path);

        Assert.Equal(12, counts.Total);
        Assert.Equal(11, counts.Passed);
        Assert.Equal(1, counts.Failed);
    }
}

public sealed class StrykerReportParserTests
{
    [Fact]
    public void Counts_statuses_and_computes_score()
    {
        var dir = TestFactory.NewTempDir();
        var path = Path.Combine(dir, "mutation-report.json");
        File.WriteAllText(path,
            """
            {
              "schemaVersion": "1",
              "files": {
                "A.cs": { "mutants": [
                  { "id": "1", "status": "Killed" },
                  { "id": "2", "status": "Killed" },
                  { "id": "3", "status": "Survived" },
                  { "id": "4", "status": "NoCoverage" },
                  { "id": "5", "status": "Timeout" }
                ]}
              }
            }
            """);

        var counts = new StrykerReportParser().Parse(path);

        Assert.Equal(2, counts.Killed);
        Assert.Equal(1, counts.Survived);
        Assert.Equal(1, counts.Timeout);
        Assert.Equal(1, counts.NoCoverage);
        // detected (killed+timeout)=3 over valid (2+1+1+1)=5 => 60%
        Assert.Equal(60, counts.Score);
    }
}
