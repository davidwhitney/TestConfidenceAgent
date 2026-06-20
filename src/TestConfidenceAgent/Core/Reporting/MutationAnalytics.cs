using System.Text.Json;
using TestConfidenceAgent.Core.Reporting.Models;

namespace TestConfidenceAgent.Core.Reporting;

/// <summary>A single mutant: what was changed, where, and whether the tests caught it.</summary>
public sealed record MutantInfo
{
    public required string MutatorName { get; init; }
    public required string Status { get; init; }
    public required string Replacement { get; init; }
    public required int StartLine { get; init; }
    public required int StartColumn { get; init; }
    public required int EndLine { get; init; }
    public required int EndColumn { get; init; }
    public string? StatusReason { get; init; }

    public bool Survived => Status.Equals("Survived", StringComparison.OrdinalIgnoreCase);
    public bool Killed => Status is "Killed" or "Timeout";
}

/// <summary>One source file with its full text and the mutants applied to it.</summary>
public sealed record MutatedFile
{
    public required string Path { get; init; }
    public required string DisplayPath { get; init; }
    public required string Source { get; init; }
    public required string Language { get; init; }
    public required IReadOnlyList<MutantInfo> Mutants { get; init; }

    public int Survived => Mutants.Count(m => m.Survived);
    public int Killed => Mutants.Count(m => m.Killed);
}

/// <summary>All mutants for one repository, merged across its source projects.</summary>
public sealed record RepoMutants
{
    public required string Slug { get; init; }
    public required string RepoPath { get; init; }
    public required IReadOnlyList<MutatedFile> Files { get; init; }

    public int Survived => Files.Sum(f => f.Survived);
    public int Killed => Files.Sum(f => f.Killed);
    public int Total => Files.Sum(f => f.Mutants.Count);
}

/// <summary>Estate-wide rollup: how mutants fared by type, and where survivors cluster.</summary>
public sealed record MutatorStat(string Name, int Survived, int Killed, int Total);
public sealed record MutantHotspot(string Slug, string RepoPath, string DisplayPath, int Survived, int Total);

public sealed record EstateMutantSummary
{
    public required IReadOnlyList<MutatorStat> ByMutator { get; init; }
    public required IReadOnlyList<MutantHotspot> Hotspots { get; init; }
    public int TotalSurvived { get; init; }
    public int TotalKilled { get; init; }
    public int TotalMutants { get; init; }
    public bool HasData => TotalMutants > 0;
}

/// <summary>
/// Loads the collected Stryker JSON reports (standard <c>mutation-testing-report-schema</c>) into a
/// structured model, and rolls them up across the estate. Powers both the custom per-repo mutant
/// view and the estate-level analytics — everything works from collected files, so it runs in
/// report-only mode with no re-execution.
/// </summary>
public sealed class MutationAnalytics
{
    /// <summary>Load and merge one repo's collected reports (deduping files by path). Null if none.</summary>
    public RepoMutants? LoadRepo(OutputLayout layout, RepoResult repo)
    {
        var dir = layout.StrykerDirectory(repo.Slug);
        if (!Directory.Exists(dir))
        {
            return null;
        }

        var reports = Directory.EnumerateFiles(dir, "mutation-report.*.json")
            .Where(p => !Path.GetFileName(p).Contains("combined", StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (reports.Count == 0)
        {
            return null;
        }

        var byPath = new Dictionary<string, MutatedFile>(StringComparer.OrdinalIgnoreCase);
        foreach (var report in reports)
        {
            JsonDocument doc;
            try
            {
                doc = JsonDocument.Parse(File.ReadAllText(report));
            }
            catch (JsonException)
            {
                continue;
            }
            using (doc)
            {
                if (!doc.RootElement.TryGetProperty("files", out var files) || files.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }
                foreach (var file in files.EnumerateObject())
                {
                    // Keyed by path → identical re-collected reports dedupe naturally; keep the richest.
                    var parsed = ParseFile(file.Name, file.Value);
                    if (parsed is not null && (!byPath.TryGetValue(file.Name, out var existing)
                        || parsed.Mutants.Count > existing.Mutants.Count))
                    {
                        byPath[file.Name] = parsed;
                    }
                }
            }
        }

        if (byPath.Count == 0)
        {
            return null;
        }

        var trimmed = TrimDisplayPaths(byPath.Values.ToList());
        return new RepoMutants
        {
            Slug = repo.Slug,
            RepoPath = repo.RelativePath,
            Files = trimmed.OrderByDescending(f => f.Survived).ThenBy(f => f.DisplayPath, StringComparer.OrdinalIgnoreCase).ToList(),
        };
    }

    /// <summary>Roll up loaded repos into estate analytics: by-mutator stats and survivor hotspots.</summary>
    public EstateMutantSummary Summarize(IReadOnlyList<RepoMutants> repos)
    {
        var byMutator = new Dictionary<string, (int survived, int killed, int total)>(StringComparer.OrdinalIgnoreCase);
        var hotspots = new List<MutantHotspot>();
        int totalSurvived = 0, totalKilled = 0, totalMutants = 0;

        foreach (var repo in repos)
        {
            foreach (var file in repo.Files)
            {
                if (file.Survived > 0)
                {
                    hotspots.Add(new MutantHotspot(repo.Slug, repo.RepoPath, file.DisplayPath, file.Survived, file.Mutants.Count));
                }
                foreach (var mutant in file.Mutants)
                {
                    totalMutants++;
                    if (mutant.Survived) totalSurvived++;
                    if (mutant.Killed) totalKilled++;

                    var name = NormaliseMutator(mutant.MutatorName);
                    var cur = byMutator.GetValueOrDefault(name);
                    byMutator[name] = (cur.survived + (mutant.Survived ? 1 : 0),
                                       cur.killed + (mutant.Killed ? 1 : 0),
                                       cur.total + 1);
                }
            }
        }

        var mutatorStats = byMutator
            .Select(kv => new MutatorStat(kv.Key, kv.Value.survived, kv.Value.killed, kv.Value.total))
            .OrderByDescending(s => s.Survived).ThenByDescending(s => s.Total)
            .ToList();

        return new EstateMutantSummary
        {
            ByMutator = mutatorStats,
            Hotspots = hotspots.OrderByDescending(h => h.Survived).ThenByDescending(h => h.Total).ToList(),
            TotalSurvived = totalSurvived,
            TotalKilled = totalKilled,
            TotalMutants = totalMutants,
        };
    }

    private static MutatedFile? ParseFile(string path, JsonElement file)
    {
        var source = file.TryGetProperty("source", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() ?? "" : "";
        var language = file.TryGetProperty("language", out var l) && l.ValueKind == JsonValueKind.String ? l.GetString() ?? "cs" : "cs";
        if (!file.TryGetProperty("mutants", out var mutants) || mutants.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var list = new List<MutantInfo>();
        foreach (var m in mutants.EnumerateArray())
        {
            var loc = m.TryGetProperty("location", out var lo) ? lo : default;
            var start = loc.ValueKind == JsonValueKind.Object && loc.TryGetProperty("start", out var st) ? st : default;
            var end = loc.ValueKind == JsonValueKind.Object && loc.TryGetProperty("end", out var en) ? en : default;
            list.Add(new MutantInfo
            {
                MutatorName = Str(m, "mutatorName") ?? "Unknown",
                Status = Str(m, "status") ?? "Unknown",
                Replacement = Str(m, "replacement") ?? "",
                StatusReason = Str(m, "statusReason"),
                StartLine = Int(start, "line"),
                StartColumn = Int(start, "column"),
                EndLine = Int(end, "line"),
                EndColumn = Int(end, "column"),
            });
        }

        return new MutatedFile
        {
            Path = path,
            DisplayPath = path,
            Source = source,
            Language = language,
            Mutants = list,
        };
    }

    /// <summary>Strip the longest shared directory prefix so display paths are concise but unambiguous.</summary>
    private static List<MutatedFile> TrimDisplayPaths(List<MutatedFile> files)
    {
        if (files.Count == 0)
        {
            return files;
        }

        var split = files.Select(f => f.Path.Replace('\\', '/').Split('/')).ToList();
        var min = split.Min(p => p.Length);
        var common = 0;
        for (; common < min - 1; common++)
        {
            var seg = split[0][common];
            if (split.Any(p => !p[common].Equals(seg, StringComparison.OrdinalIgnoreCase)))
            {
                break;
            }
        }

        return files.Zip(split, (f, p) => f with { DisplayPath = string.Join('/', p.Skip(common)) }).ToList();
    }

    private static string NormaliseMutator(string name)
    {
        var n = name.Replace(" mutation", "", StringComparison.OrdinalIgnoreCase).Trim();
        return string.IsNullOrEmpty(n) ? name : n;
    }

    private static string? Str(JsonElement e, string prop) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() : null;

    private static int Int(JsonElement e, string prop) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.Number
            ? v.GetInt32() : 0;
}
