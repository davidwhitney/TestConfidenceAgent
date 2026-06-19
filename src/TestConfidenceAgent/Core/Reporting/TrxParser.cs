using System.Xml.Linq;

namespace TestConfidenceAgent.Core.Reporting;

/// <summary>Test counts extracted from a VSTest .trx file.</summary>
public sealed record TestCounts(int Total, int Passed, int Failed, int Skipped);

/// <summary>Parses the <c>ResultSummary/Counters</c> element of a VSTest .trx report.</summary>
public static class TrxParser
{
    private static readonly XNamespace Ns = "http://microsoft.com/schemas/VisualStudio/TeamTest/2010";

    public static TestCounts Parse(string trxPath)
    {
        var doc = XDocument.Load(trxPath);
        var counters = doc.Descendants(Ns + "Counters").FirstOrDefault()
            ?? doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "Counters");

        if (counters is null)
        {
            return new TestCounts(0, 0, 0, 0);
        }

        int Read(string attr) =>
            int.TryParse(counters.Attribute(attr)?.Value, out var value) ? value : 0;

        var total = Read("total");
        var passed = Read("passed");
        var failed = Read("failed");
        var skipped = total - passed - failed;
        return new TestCounts(total, passed, failed, Math.Max(0, skipped));
    }
}
