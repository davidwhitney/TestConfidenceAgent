using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using TestConfidenceAgent.Core.Reporting.Models;

namespace TestConfidenceAgent.Core.Reporting;

/// <summary>
/// Builds a unified, interactive <b>mutant explorer</b> per repository from the per-source-project
/// Stryker JSON reports we collect. Because those reports follow the standard
/// <c>mutation-testing-report-schema</c> (a <c>files{}</c> map keyed by path), several can be merged
/// into one report and rendered with Stryker's own <c>mutation-testing-elements</c> web component —
/// the same component Stryker's HTML report uses. The result is a single file-tree + code view
/// covering all of a repo's mutated projects, instead of one HTML per source project.
///
/// The component's JS bundle is reused verbatim from one of the collected per-project HTML reports
/// (every Stryker HTML embeds the identical bundle), so the output is fully self-contained and
/// offline — no CDN, no extra dependency. If no HTML report was collected, generation is skipped
/// and the per-project JSON/HTML deep links still stand.
/// </summary>
public sealed class MutationExplorerRenderer
{
    private static readonly Regex BundleRegex =
        new(@"<script>(var MutationTestElements=.*?)</script>", RegexOptions.Singleline | RegexOptions.Compiled);

    /// <summary>
    /// Generate a <c>mutants.html</c> explorer for every repo that has collected JSON reports.
    /// Returns the set of repo slugs that got one, so the main report can deep-link them.
    /// </summary>
    public IReadOnlySet<string> GenerateAll(OutputLayout layout, RunReport report)
    {
        var generated = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? bundle = null;
        var bundleSearched = false;

        foreach (var repo in report.Repositories)
        {
            var strykerDir = layout.StrykerDirectory(repo.Slug);
            if (!Directory.Exists(strykerDir))
            {
                continue;
            }

            var jsonReports = Directory.EnumerateFiles(strykerDir, "mutation-report.*.json")
                .Where(p => !Path.GetFileName(p).Contains("combined", StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (jsonReports.Count == 0)
            {
                continue;
            }

            // Resolve the JS bundle lazily from the first available collected HTML report.
            if (!bundleSearched)
            {
                bundle = ExtractBundle(layout, report);
                bundleSearched = true;
            }
            if (bundle is null)
            {
                break; // no HTML anywhere → can't render the component; leave JSON deep links as-is
            }

            var merged = MergeReports(jsonReports);
            if (merged is null)
            {
                continue;
            }

            var html = BuildExplorer(bundle, merged, repo.RelativePath);
            File.WriteAllText(Path.Combine(strykerDir, "mutants.html"), html);
            generated.Add(repo.Slug);
        }

        return generated;
    }

    /// <summary>Pull the mutation-testing-elements JS bundle out of any collected Stryker HTML report.</summary>
    private static string? ExtractBundle(OutputLayout layout, RunReport report)
    {
        foreach (var repo in report.Repositories)
        {
            var strykerDir = layout.StrykerDirectory(repo.Slug);
            if (!Directory.Exists(strykerDir))
            {
                continue;
            }

            foreach (var htmlPath in Directory.EnumerateFiles(strykerDir, "mutation-report.*.html"))
            {
                var match = BundleRegex.Match(File.ReadAllText(htmlPath));
                if (match.Success)
                {
                    return match.Groups[1].Value;
                }
            }
        }
        return null;
    }

    /// <summary>Merge standard-schema reports: union of <c>files</c>/<c>testFiles</c>, last thresholds win.</summary>
    private static string? MergeReports(IReadOnlyList<string> jsonReports)
    {
        var files = new Dictionary<string, JsonElement>();
        var testFiles = new Dictionary<string, JsonElement>();
        JsonElement? thresholds = null;
        string schemaVersion = "2";
        var docs = new List<JsonDocument>();

        try
        {
            foreach (var path in jsonReports)
            {
                JsonDocument doc;
                try
                {
                    doc = JsonDocument.Parse(File.ReadAllText(path));
                }
                catch (JsonException)
                {
                    continue;
                }
                docs.Add(doc);
                var root = doc.RootElement;

                if (root.TryGetProperty("files", out var f) && f.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in f.EnumerateObject())
                    {
                        files[prop.Name] = prop.Value; // keyed by path → identical re-runs dedupe naturally
                    }
                }
                if (root.TryGetProperty("testFiles", out var tf) && tf.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in tf.EnumerateObject())
                    {
                        testFiles[prop.Name] = prop.Value;
                    }
                }
                if (root.TryGetProperty("thresholds", out var th))
                {
                    thresholds = th;
                }
                if (root.TryGetProperty("schemaVersion", out var sv) && sv.ValueKind == JsonValueKind.String)
                {
                    schemaVersion = sv.GetString() ?? schemaVersion;
                }
            }

            if (files.Count == 0)
            {
                return null;
            }

            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream))
            {
                writer.WriteStartObject();
                writer.WriteString("schemaVersion", schemaVersion);
                if (thresholds is { } t)
                {
                    writer.WritePropertyName("thresholds");
                    t.WriteTo(writer);
                }
                writer.WritePropertyName("files");
                writer.WriteStartObject();
                foreach (var (name, value) in files)
                {
                    writer.WritePropertyName(name);
                    value.WriteTo(writer);
                }
                writer.WriteEndObject();
                if (testFiles.Count > 0)
                {
                    writer.WritePropertyName("testFiles");
                    writer.WriteStartObject();
                    foreach (var (name, value) in testFiles)
                    {
                        writer.WritePropertyName(name);
                        value.WriteTo(writer);
                    }
                    writer.WriteEndObject();
                }
                writer.WriteEndObject();
            }
            return Encoding.UTF8.GetString(stream.ToArray());
        }
        finally
        {
            foreach (var doc in docs)
            {
                doc.Dispose();
            }
        }
    }

    private static string BuildExplorer(string bundle, string mergedJson, string title)
    {
        var safeTitle = System.Net.WebUtility.HtmlEncode(title);
        return "<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"UTF-8\">" +
               "<meta name=\"viewport\" content=\"width=device-width, initial-scale=1.0\">" +
               $"<title>Mutants — {safeTitle}</title>" +
               $"<script>{bundle}</script></head><body>" +
               $"<mutation-test-report-app title-postfix=\"{safeTitle}\"></mutation-test-report-app>" +
               "<script>" +
               "const app=document.querySelector('mutation-test-report-app');" +
               $"app.report={mergedJson};" +
               "function applyTheme(){document.body.style.backgroundColor=app.themeBackgroundColor;}" +
               "app.addEventListener('theme-changed',applyTheme);applyTheme();" +
               "</script></body></html>";
    }
}
