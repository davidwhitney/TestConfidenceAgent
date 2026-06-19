using System.Text.Json;

namespace TestConfidenceAgent.Core.Reporting;

/// <summary>
/// Parses the JSON report emitted by Jest (<c>--json</c>) and Vitest
/// (<c>--reporter=json</c>), which share the same <c>numTotalTests</c> shape.
/// </summary>
public static class JsTestReportParser
{
    public static TestCounts Parse(string jsonPath)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(jsonPath));
        var root = doc.RootElement;

        int Read(string name) =>
            root.TryGetProperty(name, out var value) && value.TryGetInt32(out var i) ? i : 0;

        var total = Read("numTotalTests");
        var passed = Read("numPassedTests");
        var failed = Read("numFailedTests");
        var pending = Read("numPendingTests") + Read("numTodoTests");
        return new TestCounts(total, passed, failed, pending);
    }
}
