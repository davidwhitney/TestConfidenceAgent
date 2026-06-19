using System.Text.Json;
using System.Text.Json.Serialization;

namespace TestConfidenceAgent.Core.Reporting;

/// <summary>
/// Centralises the on-disk layout of a run's output directory so every command
/// reads and writes to the same well-known locations.
/// <code>
/// &lt;output&gt;/
///   run-manifest.json
///   index.json
///   repos/&lt;slug&gt;/
///     baseline/   (trx / vitest json / jest json)
///     stryker/    (mutation-report.json, html, logs)
///     repo-result.json
///   report/index.html
/// </code>
/// </summary>
public sealed class OutputLayout(string outputPath)
{
    public string Root { get; } = Path.GetFullPath(outputPath);

    public string ManifestFile => Path.Combine(Root, "run-manifest.json");
    public string IndexFile => Path.Combine(Root, "index.json");
    public string ReportDirectory => Path.Combine(Root, "report");
    public string ReportFile => Path.Combine(ReportDirectory, "index.html");
    public string ReposDirectory => Path.Combine(Root, "repos");

    public string RepoDirectory(string slug) => Path.Combine(ReposDirectory, slug);
    public string BaselineDirectory(string slug) => Path.Combine(RepoDirectory(slug), "baseline");
    public string StrykerDirectory(string slug) => Path.Combine(RepoDirectory(slug), "stryker");
    public string RepoResultFile(string slug) => Path.Combine(RepoDirectory(slug), "repo-result.json");

    public void EnsureRoot() => Directory.CreateDirectory(Root);

    public void EnsureRepoDirectories(string slug)
    {
        Directory.CreateDirectory(BaselineDirectory(slug));
        Directory.CreateDirectory(StrykerDirectory(slug));
    }

    /// <summary>Shared JSON options: indented, camelCase, enums as strings.</summary>
    public static JsonSerializerOptions Json { get; } = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public void WriteJson<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(value, Json));
    }

    public T? ReadJson<T>(string path) =>
        File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path), Json) : default;
}
