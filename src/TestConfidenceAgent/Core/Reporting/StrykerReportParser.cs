using System.Text.Json;
using TestConfidenceAgent.Core.Reporting.Models;

namespace TestConfidenceAgent.Core.Reporting;

/// <summary>
/// Parses the Stryker mutation-report.json (the standard mutation-testing-elements
/// schema, shared by Stryker.NET and Stryker-JS) into roll-up <see cref="MutationCounts"/>.
/// Each mutant has a "status" such as Killed, Survived, Timeout, NoCoverage, etc.
/// </summary>
public sealed class StrykerReportParser
{
    public MutationCounts Parse(string reportPath)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(reportPath));
        return ParseElement(doc.RootElement);
    }

    public MutationCounts ParseElement(JsonElement root)
    {
        int killed = 0, survived = 0, timeout = 0, noCoverage = 0, compileErrors = 0, ignored = 0;

        if (root.TryGetProperty("files", out var files) && files.ValueKind == JsonValueKind.Object)
        {
            foreach (var file in files.EnumerateObject())
            {
                if (!file.Value.TryGetProperty("mutants", out var mutants) || mutants.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                foreach (var mutant in mutants.EnumerateArray())
                {
                    var status = mutant.TryGetProperty("status", out var s) ? s.GetString() : null;
                    switch (status?.ToLowerInvariant())
                    {
                        case "killed": killed++; break;
                        case "survived": survived++; break;
                        case "timeout": timeout++; break;
                        case "nocoverage": noCoverage++; break;
                        case "compileerror": compileErrors++; break;
                        case "ignored": ignored++; break;
                    }
                }
            }
        }

        return new MutationCounts
        {
            Killed = killed,
            Survived = survived,
            Timeout = timeout,
            NoCoverage = noCoverage,
            CompileErrors = compileErrors,
            Ignored = ignored,
        };
    }
}
