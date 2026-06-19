using System.Globalization;
using System.Xml.Linq;
using TestConfidenceAgent.Core.Reporting.Models;

namespace TestConfidenceAgent.Core.Reporting;

/// <summary>
/// Parses Cobertura coverage XML (produced by coverlet via
/// <c>dotnet test --collect:"XPlat Code Coverage"</c>) into a <see cref="CoverageResult"/>.
/// Multiple files (one per test project) are aggregated by summing covered/valid lines.
/// </summary>
public static class CoberturaParser
{
    public static CoverageResult? ParseMany(IEnumerable<string> coberturaFiles)
    {
        long linesCovered = 0, linesValid = 0;
        double branchRateSum = 0;
        var count = 0;

        foreach (var file in coberturaFiles)
        {
            try
            {
                var root = XDocument.Load(file).Root;
                if (root is null) continue;

                linesCovered += ReadLong(root, "lines-covered");
                linesValid += ReadLong(root, "lines-valid");
                branchRateSum += ReadDouble(root, "branch-rate");
                count++;
            }
            catch (Exception ex) when (ex is System.Xml.XmlException or IOException)
            {
                // Skip unreadable coverage files.
            }
        }

        if (count == 0 || linesValid == 0)
        {
            return null;
        }

        return new CoverageResult
        {
            LinesCovered = (int)linesCovered,
            LinesValid = (int)linesValid,
            LinePercent = Math.Round((double)linesCovered / linesValid * 100, 1),
            BranchPercent = Math.Round(branchRateSum / count * 100, 1),
        };
    }

    private static long ReadLong(XElement root, string attr) =>
        long.TryParse(root.Attribute(attr)?.Value, NumberStyles.Any, CultureInfo.InvariantCulture, out var v) ? v : 0;

    private static double ReadDouble(XElement root, string attr) =>
        double.TryParse(root.Attribute(attr)?.Value, NumberStyles.Any, CultureInfo.InvariantCulture, out var v) ? v : 0;
}
