using System.Net;
using System.Text;
using TestConfidenceAgent.Core.Reporting.Models;

namespace TestConfidenceAgent.Core.Reporting;

/// <summary>Optional extras the report can deep-link or surface, all derived from collected files.</summary>
public sealed record ReportExtras
{
    /// <summary>Repos with an official merged mutation-testing-elements explorer (mutants.html).</summary>
    public IReadOnlySet<string> ExplorerSlugs { get; init; } = new HashSet<string>();

    /// <summary>Repos with our custom mutant view (mutants-view.html).</summary>
    public IReadOnlySet<string> CustomViewSlugs { get; init; } = new HashSet<string>();

    /// <summary>Estate-wide mutant rollup (by-type survivors + hotspots), or null to omit the section.</summary>
    public EstateMutantSummary? MutantSummary { get; init; }
}

/// <summary>
/// Renders a <see cref="RunReport"/> into a single self-contained HTML file (inline CSS,
/// no external assets). Surfaces, per project: a composite confidence scorecard, baseline
/// test results and raw coverage, the per-suite breakdown with any suites excluded from
/// mutation (and why), and the per-source-project mutation scores.
/// </summary>
public sealed class HtmlReportRenderer
{
    public string Render(RunReport report) => Render(report, new ReportExtras());

    /// <summary>
    /// Render the estate report. <see cref="ReportExtras"/> carries which repos have a unified
    /// official explorer (<c>mutants.html</c>) and our custom view (<c>mutants-view.html</c>) to
    /// deep-link, plus the estate-wide mutant analytics to surface.
    /// </summary>
    public string Render(RunReport report, ReportExtras extras)
    {
        var explorerSlugs = extras.ExplorerSlugs;
        var customViewSlugs = extras.CustomViewSlugs;
        var sb = new StringBuilder();
        var totals = report.Totals;
        var allProjects = report.Repositories.SelectMany(r => r.Projects).ToList();
        var overall = ConfidenceCalculator.ForProjects(allProjects);
        var avgCoverage = AverageCoverage(allProjects);

        sb.Append("<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\">");
        sb.Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">");
        sb.Append("<title>TestConfidenceAgent Report</title>");
        sb.Append("<style>").Append(Css).Append("</style></head><body>");

        sb.Append("<header><h1>TestConfidenceAgent — Test Confidence Report</h1>");
        if (report.Manifest is { } m)
        {
            sb.Append("<p class=\"meta\">Root: ").Append(Enc(m.RootPath))
              .Append(" &middot; Repositories: ").Append(m.RepositoryCount)
              .Append(" &middot; Started: ").Append(Enc(m.StartedUtc))
              .Append("</p>");
        }
        sb.Append("</header>");

        // Classify every project once, with a stable anchor id, so the summary, the index table
        // and the per-repo sections all agree and can deep-link to one another.
        var entries = BuildEntries(report);

        // Headline scorecard.
        sb.Append("<section class=\"cards\">");
        sb.Append(GradeCard("Estate confidence", overall));
        sb.Append(Card("Mutation score", $"{totals.Score}%", ScoreClass(totals.Score)));
        sb.Append(Card("Line coverage", avgCoverage is null ? "—" : $"{avgCoverage}%", avgCoverage is null ? "" : ScoreClass(avgCoverage.Value)));
        sb.Append(Card("Repositories", report.Repositories.Count.ToString()));
        sb.Append(Card(".NET projects", entries.Count.ToString()));
        sb.Append(Card("Mutants killed", totals.Killed.ToString()));
        sb.Append("</section>");

        RenderEstateSummary(sb, entries);
        if (extras.MutantSummary is { HasData: true } ms)
        {
            RenderMutantAnalytics(sb, ms);
        }

        // Prominent flags: where failing tests prevented mutation runs.
        if (overall.Flags.Count > 0)
        {
            sb.Append("<section class=\"flags\"><h2>⚠ Coverage gaps from failing tests</h2><ul>");
            foreach (var flag in overall.Flags)
            {
                sb.Append("<li>").Append(Enc(flag)).Append("</li>");
            }
            sb.Append("</ul></section>");
        }

        RenderIndex(sb, entries);

        string? lastRepo = null;
        foreach (var entry in entries)
        {
            if (entry.RepoPath != lastRepo)
            {
                if (lastRepo is not null) sb.Append("</section>");
                sb.Append("<section class=\"repo\" id=\"").Append(entry.RepoAnchor).Append("\"><h2>")
                  .Append(Enc(entry.RepoPath));
                if (customViewSlugs.Contains(entry.Repo.Slug))
                {
                    sb.Append(" <a class=\"explorelink\" href=\"../repos/").Append(Uri.EscapeDataString(entry.Repo.Slug))
                      .Append("/stryker/mutants-view.html\" target=\"_blank\">🔬 Mutants</a>");
                }
                if (explorerSlugs.Contains(entry.Repo.Slug))
                {
                    sb.Append(" <a class=\"explorelink alt\" href=\"../repos/").Append(Uri.EscapeDataString(entry.Repo.Slug))
                      .Append("/stryker/mutants.html\" target=\"_blank\">Stryker report</a>");
                }
                sb.Append(" <a class=\"toplink\" href=\"#index\">↑ index</a></h2>");
                lastRepo = entry.RepoPath;
            }
            RenderProject(sb, entry);
        }
        if (lastRepo is not null) sb.Append("</section>");

        sb.Append("<footer><p>Confidence = mutation score × line coverage (the share of the codebase that is both exercised by tests and resistant to mutation). Low coverage caps the grade regardless of how well the covered code is tested; projects with no coverage data are left <em>Unrated</em>. Generated by TestConfidenceAgent.</p></footer>");
        sb.Append("</body></html>");
        return sb.ToString();
    }

    /// <summary>One mutable-project row: the project, its repo, confidence, and a stable anchor.</summary>
    private sealed record Entry
    {
        public required RepoResult Repo { get; init; }
        public required ProjectResult Project { get; init; }
        public required ConfidenceScore Score { get; init; }
        public required string Anchor { get; init; }
        public string RepoPath => Repo.RelativePath;
        public string RepoAnchor => "repo-" + Slug(Repo.RelativePath);
    }

    private static List<Entry> BuildEntries(RunReport report)
    {
        var entries = new List<Entry>();
        var seen = 0;
        foreach (var repo in report.Repositories)
        {
            foreach (var project in repo.Projects)
            {
                entries.Add(new Entry
                {
                    Repo = repo,
                    Project = project,
                    Score = ConfidenceCalculator.ForProject(project),
                    Anchor = "proj-" + (seen++),
                });
            }
        }
        return entries;
    }

    // Estate-level summary: how the portfolio breaks down by grade and by stage outcome, plus the
    // strongest and weakest rated projects — the at-a-glance overview for a large estate.
    private static void RenderEstateSummary(StringBuilder sb, IReadOnlyList<Entry> entries)
    {
        var rated = entries.Where(e => e.Score.IsRated).ToList();
        var unrated = entries.Count(e => e.Score.Grade == "Unrated");
        var na = entries.Count(e => e.Score.Grade == "N/A");

        sb.Append("<section class=\"summary\"><h2>Estate overview</h2>");

        // Grade distribution bar.
        sb.Append("<div class=\"gradebar\">");
        foreach (var g in new[] { "A", "B", "C", "D", "F" })
        {
            var n = rated.Count(e => e.Score.Grade == g);
            if (n == 0) continue;
            var pct = entries.Count == 0 ? 0 : Math.Round(100.0 * n / entries.Count);
            sb.Append("<div class=\"seg grade-").Append(g).Append("\" style=\"flex:").Append(n)
              .Append("\" title=\"").Append(n).Append(" graded ").Append(g).Append("\">")
              .Append(g).Append(" ").Append(n).Append("</div>");
            _ = pct;
        }
        if (unrated > 0)
            sb.Append("<div class=\"seg grade-NA\" style=\"flex:").Append(unrated).Append("\" title=\"no coverage data\">Unrated ").Append(unrated).Append("</div>");
        sb.Append("</div>");

        // Outcome counts.
        sb.Append("<div class=\"statline\">")
          .Append(Stat(rated.Count, "rated"))
          .Append(Stat(unrated, "unrated (no coverage)"))
          .Append(Stat(na, "no mutation data"))
          .Append("</div>");

        // Strongest / weakest rated projects, deep-linked.
        if (rated.Count > 0)
        {
            var best = rated.OrderByDescending(e => e.Score.Overall).Take(5).ToList();
            var worst = rated.OrderBy(e => e.Score.Overall).Take(5).ToList();
            sb.Append("<div class=\"toplists\">");
            sb.Append("<div><h3>🏆 Strongest</h3><ol>");
            foreach (var e in best) sb.Append(TopListItem(e));
            sb.Append("</ol></div><div><h3>⚠ Weakest</h3><ol>");
            foreach (var e in worst) sb.Append(TopListItem(e));
            sb.Append("</ol></div></div>");
        }

        sb.Append("</section>");
    }

    // Estate-level mutant analytics: which mutator types survive most (what classes of bug the
    // tests miss across the whole estate) and where survivors cluster — each hotspot deep-linked
    // to that repo's custom mutant view.
    private static void RenderMutantAnalytics(StringBuilder sb, EstateMutantSummary ms)
    {
        sb.Append("<section class=\"summary mutants\"><h2>Mutant analytics <span class=\"muted\">(")
          .Append(ms.TotalSurvived).Append(" survived of ").Append(ms.TotalMutants).Append(" mutants)</span></h2>");

        // Survived-by-mutator bar list (top 12 by survivor count).
        var top = ms.ByMutator.Where(m => m.Survived > 0).Take(12).ToList();
        var max = top.Count > 0 ? top.Max(m => m.Survived) : 1;
        sb.Append("<div class=\"toplists\"><div><h3>Survived mutants by type</h3><div class=\"mutbars\">");
        foreach (var m in top)
        {
            var pct = Math.Max(2, (int)Math.Round(100.0 * m.Survived / max));
            var kr = m.Total > 0 ? Math.Round(100.0 * m.Killed / m.Total) : 0;
            sb.Append("<div class=\"mutbar\"><div class=\"ml\">").Append(Enc(m.Name)).Append("</div>")
              .Append("<div class=\"mtrack\"><div class=\"mfill\" style=\"width:").Append(pct).Append("%\"></div></div>")
              .Append("<div class=\"mn\">").Append(m.Survived).Append(" <span class=\"muted\">/ ").Append(m.Total)
              .Append(" (").Append(kr).Append("% killed)</span></div></div>");
        }
        sb.Append("</div></div>");

        // Survivor hotspots (top 15 files), deep-linked to the repo's custom view.
        sb.Append("<div><h3>Survived-mutant hotspots</h3><table class=\"mini\"><thead><tr>")
          .Append("<th>Survived</th><th>File</th><th>Repository</th></tr></thead><tbody>");
        foreach (var h in ms.Hotspots.Take(15))
        {
            sb.Append("<tr><td class=\"bad\"><b>").Append(h.Survived).Append("</b> <span class=\"muted\">/ ").Append(h.Total).Append("</span></td>")
              .Append("<td><a href=\"../repos/").Append(Uri.EscapeDataString(h.Slug)).Append("/stryker/mutants-view.html\" target=\"_blank\">")
              .Append(Enc(h.DisplayPath)).Append("</a></td>")
              .Append("<td class=\"muted\">").Append(Enc(h.RepoPath)).Append("</td></tr>");
        }
        sb.Append("</tbody></table></div></div></section>");
    }

    private static string TopListItem(Entry e) =>
        $"<li><a href=\"#{e.Anchor}\">{Enc(e.Project.Name)}</a> " +
        $"<span class=\"grade grade-{GradeClass(e.Score.Grade)}\">{e.Score.Grade} · {e.Score.Overall}</span> " +
        $"<span class=\"muted\">{Enc(e.RepoPath)}</span></li>";

    private static string Stat(int n, string label) =>
        $"<span class=\"stat\"><b>{n}</b> {Enc(label)}</span>";

    // Sortable index: one row per project, deep-linked to its section below.
    private static void RenderIndex(StringBuilder sb, IReadOnlyList<Entry> entries)
    {
        sb.Append("<section class=\"index\" id=\"index\"><h2>Repository index <span class=\"muted\">(")
          .Append(entries.Count).Append(" projects — click a row to jump)</span></h2>");
        sb.Append("<table class=\"indextable\"><thead><tr>")
          .Append("<th>Grade</th><th>Confidence</th><th>Project</th><th>Repository</th>")
          .Append("<th>Mutation</th><th>Coverage</th></tr></thead><tbody>");

        foreach (var e in entries.OrderByDescending(x => x.Score.IsRated).ThenByDescending(x => x.Score.Overall))
        {
            var mut = e.Project.Mutation;
            var mutText = mut?.Status == StageStatus.Succeeded ? $"{mut.Counts.Score}%"
                : mut?.Status.ToString() ?? "—";
            var cov = e.Project.Baseline?.Coverage?.LinePercent;
            sb.Append("<tr onclick=\"location.hash='").Append(e.Anchor).Append("'\">")
              .Append("<td><span class=\"grade grade-").Append(GradeClass(e.Score.Grade)).Append("\">").Append(Enc(e.Score.Grade)).Append("</span></td>")
              .Append("<td>").Append(e.Score.IsRated ? e.Score.Overall.ToString() : "—").Append("</td>")
              .Append("<td><a href=\"#").Append(e.Anchor).Append("\">").Append(Enc(e.Project.Name)).Append("</a></td>")
              .Append("<td class=\"muted\">").Append(Enc(e.RepoPath)).Append("</td>")
              .Append("<td>").Append(Enc(mutText)).Append("</td>")
              .Append("<td>").Append(cov is null ? "—" : $"{cov}%").Append("</td>")
              .Append("</tr>");
        }
        sb.Append("</tbody></table></section>");
    }

    private static void RenderProject(StringBuilder sb, Entry entry)
    {
        var project = entry.Project;
        var score = entry.Score;
        sb.Append("<div class=\"project\" id=\"").Append(entry.Anchor).Append("\">");
        sb.Append("<div class=\"project-head\"><h3>").Append(Enc(project.Name)).Append("</h3>");
        sb.Append("<span class=\"grade grade-").Append(GradeClass(score.Grade)).Append("\">").Append(score.Grade);
        if (score.IsRated)
        {
            sb.Append(" · ").Append(score.Overall);
        }
        sb.Append("</span></div>");

        // Confidence signal breakdown.
        if (score.Components.Count > 0)
        {
            sb.Append("<table class=\"mini\"><thead><tr><th>Signal</th><th>Score</th><th>Detail</th></tr></thead><tbody>");
            foreach (var c in score.Components)
            {
                sb.Append("<tr><td>").Append(Enc(c.Name)).Append("</td>")
                  .Append("<td class=\"").Append(ScoreClass(c.Value)).Append("\">").Append(Math.Round(c.Value, 1)).Append("</td>")
                  .Append("<td class=\"muted\">").Append(Enc(c.Detail)).Append("</td></tr>");
            }
            sb.Append("</tbody></table>");
        }

        // Coverage line (or why it is missing).
        if (project.Baseline?.Coverage is { } cov)
        {
            sb.Append("<p class=\"cov\">Coverage: <strong class=\"").Append(ScoreClass(cov.LinePercent)).Append("\">")
              .Append(cov.LinePercent).Append("%</strong> line, ").Append(cov.BranchPercent).Append("% branch ")
              .Append("<span class=\"muted\">(").Append(cov.LinesCovered).Append("/").Append(cov.LinesValid).Append(" lines)</span></p>");
        }
        else if (project.Baseline?.CoverageNote is { } note)
        {
            sb.Append("<p class=\"cov muted\">Coverage: ").Append(Enc(note)).Append("</p>");
        }

        // Test suites (baseline) with exclusion flags.
        var suites = project.Baseline?.Suites ?? [];
        if (suites.Count > 0)
        {
            sb.Append("<h4>Test suites</h4><table><thead><tr>")
              .Append("<th>Suite</th><th>Status</th><th>Passed</th><th>Failed</th><th>Mutation</th></tr></thead><tbody>");
            foreach (var s in suites)
            {
                var used = s.IsMutationCandidate;
                sb.Append("<tr><td>").Append(Enc(s.Name)).Append("</td>")
                  .Append("<td class=\"").Append(s.Status == StageStatus.Succeeded ? "ok" : "bad").Append("\">").Append(s.Status).Append("</td>")
                  .Append("<td>").Append(s.PassedTests).Append("/").Append(s.TotalTests).Append("</td>")
                  .Append("<td>").Append(s.FailedTests).Append("</td>")
                  .Append("<td>").Append(used
                      ? "<span class=\"tag det\">used</span>"
                      : $"<span class=\"tag warn-tag\">excluded</span> <span class=\"muted\">{Enc(s.ExclusionReason ?? "")}</span>")
                  .Append("</td></tr>");
            }
            sb.Append("</tbody></table>");
        }

        // Per-source mutation breakdown.
        var mutation = project.Mutation;
        if (mutation?.Projects is { Count: > 0 })
        {
            sb.Append("<h4>Mutation by project</h4><table><thead><tr>")
              .Append("<th>Project</th><th>Score</th><th>Killed</th><th>Survived</th><th>Timeout</th><th>No cov.</th><th>Report</th></tr></thead><tbody>");
            foreach (var p in mutation.Projects)
            {
                if (p.Status == StageStatus.Succeeded)
                {
                    sb.Append("<tr><td>").Append(Enc(p.ProjectName)).Append("</td>")
                      .Append("<td class=\"").Append(ScoreClass(p.Counts.Score)).Append("\">").Append(p.Counts.Score).Append("%</td>")
                      .Append("<td>").Append(p.Counts.Killed).Append("</td>")
                      .Append("<td>").Append(p.Counts.Survived).Append("</td>")
                      .Append("<td>").Append(p.Counts.Timeout).Append("</td>")
                      .Append("<td>").Append(p.Counts.NoCoverage).Append("</td>")
                      .Append("<td>").Append(ReportLinks(entry.Repo.Slug, p)).Append("</td></tr>");
                }
                else
                {
                    sb.Append("<tr><td>").Append(Enc(p.ProjectName)).Append("</td>")
                      .Append("<td colspan=\"6\" class=\"muted\">").Append(Enc(p.Message ?? "no result")).Append("</td></tr>");
                }
            }
            sb.Append("</tbody></table>");
        }
        else if (mutation is { Status: StageStatus.Failed })
        {
            sb.Append("<p class=\"bad\">Mutation run failed: ").Append(Enc(mutation.Message ?? "")).Append("</p>");
        }

        sb.Append("</div>");
    }

    private static double? AverageCoverage(IReadOnlyList<ProjectResult> projects)
    {
        var covs = projects.Select(p => p.Baseline?.Coverage?.LinePercent).Where(c => c is not null).Select(c => c!.Value).ToList();
        return covs.Count == 0 ? null : Math.Round(covs.Average(), 1);
    }

    private static string GradeCard(string label, ConfidenceScore score) =>
        $"<div class=\"card grade-card grade-{GradeClass(score.Grade)}\"><div class=\"label\">{Enc(label)}</div>" +
        $"<div class=\"value\">{Enc(score.Grade)}</div><div class=\"sub\">{(score.IsRated ? $"{score.Overall}/100" : "no coverage data")}</div></div>";

    private static string GradeClass(string grade) => grade switch
    {
        "A" or "B" or "C" or "D" or "F" => grade,
        _ => "NA",
    };

    private static string Card(string label, string value, string valueClass = "") =>
        $"<div class=\"card\"><div class=\"label\">{Enc(label)}</div><div class=\"value {valueClass}\">{Enc(value)}</div></div>";

    private static string ScoreClass(double score) => score switch
    {
        >= 80 => "good",
        >= 60 => "warn",
        _ => "bad",
    };

    // Deep links to the per-source Stryker reports collected under repos/<slug>/stryker/. The
    // report lives at <output>/report/index.html, so artifacts are one directory up.
    private static string ReportLinks(string slug, SourceMutationResult p)
    {
        var links = new List<string>();
        if (p.HtmlReportFile is not null)
            links.Add($"<a href=\"../repos/{Uri.EscapeDataString(slug)}/{EncPath(p.HtmlReportFile)}\" target=\"_blank\">html</a>");
        if (p.ReportFile is not null)
            links.Add($"<a href=\"../repos/{Uri.EscapeDataString(slug)}/{EncPath(p.ReportFile)}\" target=\"_blank\">json</a>");
        return links.Count > 0 ? string.Join(" · ", links) : "<span class=\"muted\">—</span>";
    }

    private static string EncPath(string relative) =>
        string.Join('/', relative.Replace('\\', '/').Split('/').Select(Uri.EscapeDataString));

    // Stable, url/anchor-safe slug from a repo path.
    private static string Slug(string text)
    {
        var chars = text.Select(c => char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : '-').ToArray();
        return new string(chars).Trim('-');
    }

    private static string Enc(string? text) => WebUtility.HtmlEncode(text ?? string.Empty);

    private const string Css =
        """
        :root{color-scheme:light dark}
        *{box-sizing:border-box}
        body{font-family:-apple-system,Segoe UI,Roboto,Helvetica,Arial,sans-serif;margin:0;padding:0 1.5rem 3rem;line-height:1.5;color:#1b1b1b;background:#fafafa}
        header{padding:1.5rem 0;border-bottom:1px solid #e0e0e0}
        h1{margin:0;font-size:1.5rem}h2{font-size:1.15rem}h3{margin:0;font-size:1.05rem}h4{margin:1rem 0 .35rem;font-size:.9rem;color:#555;text-transform:uppercase;letter-spacing:.03em}
        .meta{color:#666;font-size:.85rem;margin:.25rem 0 0}
        .cards{display:flex;flex-wrap:wrap;gap:1rem;margin:1.5rem 0}
        .card{background:#fff;border:1px solid #e5e5e5;border-radius:8px;padding:1rem 1.25rem;min-width:120px;box-shadow:0 1px 2px rgba(0,0,0,.04)}
        .card .label{font-size:.75rem;text-transform:uppercase;letter-spacing:.04em;color:#888}
        .card .value{font-size:1.6rem;font-weight:600;margin-top:.25rem}
        .card .sub{font-size:.8rem;color:#888}
        .grade-card{color:#fff}.grade-A{background:#1a7f37;border-color:#1a7f37}.grade-B{background:#3a9c52;border-color:#3a9c52}
        .grade-C{background:#b88300;border-color:#b88300}.grade-D{background:#d4691e;border-color:#d4691e}.grade-F{background:#cf222e;border-color:#cf222e}.grade-NA{background:#6e7781;border-color:#6e7781}.grade-card .label,.grade-card .sub{color:rgba(255,255,255,.85)}
        .value.good,.good{color:#1a7f37}.value.warn,.warn{color:#b88300}.value.bad,.bad{color:#cf222e}
        .flags{background:#fff8e6;border:1px solid #f0d98c;border-radius:8px;padding:.75rem 1.25rem;margin:1rem 0}
        .flags h2{margin:.25rem 0;font-size:1rem;color:#8a6d00}.flags ul{margin:.25rem 0 .5rem 1rem}.flags li{font-size:.88rem}
        section.repo{margin:2rem 0}
        .project{background:#fff;border:1px solid #e5e5e5;border-radius:8px;padding:1rem 1.25rem;margin:1rem 0}
        .project-head{display:flex;align-items:center;justify-content:space-between}
        .grade{font-weight:700;border-radius:6px;padding:.2rem .6rem;color:#fff}
        table{width:100%;border-collapse:collapse;margin:.35rem 0}
        table.mini{max-width:640px}
        th,td{text-align:left;padding:.45rem .65rem;border-bottom:1px solid #f0f0f0;font-size:.88rem}
        th{background:#f6f8fa;font-weight:600}
        .ok{color:#1a7f37}.muted{color:#999}
        .cov{font-size:.9rem;margin:.5rem 0}
        .tag{display:inline-block;font-size:.7rem;border-radius:4px;padding:.05rem .35rem}
        .tag.det{background:#e6ffed;color:#1a7f37}.tag.warn-tag{background:#fff1c9;color:#8a6d00}
        .summary{background:#fff;border:1px solid #e5e5e5;border-radius:8px;padding:1rem 1.25rem;margin:1rem 0}
        .gradebar{display:flex;gap:2px;border-radius:6px;overflow:hidden;margin:.5rem 0 1rem}
        .gradebar .seg{color:#fff;font-size:.8rem;font-weight:600;padding:.4rem .5rem;text-align:center;white-space:nowrap;min-width:2.5rem}
        .statline{display:flex;flex-wrap:wrap;gap:1.25rem;margin:.25rem 0}
        .stat{font-size:.88rem;color:#666}.stat b{color:#1b1b1b;font-size:1.05rem}
        .toplists{display:flex;flex-wrap:wrap;gap:2rem;margin-top:1rem}
        .toplists>div{flex:1;min-width:280px}.toplists h3{font-size:.95rem;margin:.25rem 0}
        .toplists ol{margin:.25rem 0;padding-left:1.4rem}.toplists li{font-size:.85rem;margin:.2rem 0}
        .toplists .grade{font-size:.72rem;padding:.05rem .4rem}
        .index{margin:1.5rem 0}
        .indextable{background:#fff;border:1px solid #e5e5e5;border-radius:8px;overflow:hidden}
        .indextable tbody tr{cursor:pointer}.indextable tbody tr:hover{background:#f6f8fa}
        .indextable .grade{font-size:.72rem;padding:.1rem .45rem}
        a{color:#0969da;text-decoration:none}a:hover{text-decoration:underline}
        .toplink{font-size:.72rem;font-weight:400;margin-left:.5rem}
        .explorelink{font-size:.78rem;font-weight:600;margin-left:.5rem;background:#0969da;color:#fff;padding:.15rem .5rem;border-radius:5px}
        .explorelink:hover{text-decoration:none;background:#0a5cc4}
        .explorelink.alt{background:#6e7781}.explorelink.alt:hover{background:#57606a}
        .mutbars{margin-top:.4rem}
        .mutbar{display:grid;grid-template-columns:170px 1fr 150px;align-items:center;gap:.6rem;margin:.25rem 0;font-size:.82rem}
        .mutbar .ml{overflow:hidden;text-overflow:ellipsis;white-space:nowrap}
        .mutbar .mtrack{background:#f0f0f0;border-radius:4px;height:.85rem;overflow:hidden}
        .mutbar .mfill{background:#cf222e;height:100%}
        .mutbar .mn{font-variant-numeric:tabular-nums;font-weight:600}
        footer{margin-top:2rem;color:#999;font-size:.78rem;text-align:center}
        """;
}
