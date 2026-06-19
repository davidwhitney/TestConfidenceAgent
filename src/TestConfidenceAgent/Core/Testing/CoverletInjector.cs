using System.Xml.Linq;

namespace TestConfidenceAgent.Core.Testing;

/// <summary>What an injection touched: the test project names, and every file edited.</summary>
public sealed record CoverletInjectionResult
{
    /// <summary>Names of the test projects that were modified.</summary>
    public IReadOnlyList<string> ProjectNames { get; init; } = [];

    /// <summary>Full paths of all files edited (test csproj files + a CPM props file, if used).</summary>
    public IReadOnlyList<string> ModifiedFiles { get; init; } = [];
}

/// <summary>
/// Injects <c>coverlet.collector</c> into test projects that lack it, so a baseline run
/// produces code coverage. When operating in a disposable git worktree the edits are thrown
/// away with it; when operating in place on the real checkout, <see cref="Revert"/> removes
/// exactly the references that were added. Handles Central Package Management (CPM): when a
/// <c>Directory.Packages.props</c> is in effect, the package version is added there and the
/// reference is emitted without a version (as CPM requires).
/// </summary>
public sealed class CoverletInjector
{
    private const string Package = "coverlet.collector";

    /// <summary>
    /// Ensure every test project under <paramref name="worktreePath"/> references
    /// coverlet.collector, returning the projects modified and the files edited.
    /// </summary>
    public CoverletInjectionResult Ensure(string worktreePath, string version)
    {
        var needing = ProjectInspector.EnumerateCsproj(worktreePath)
            .Where(ProjectInspector.IsTestProject)
            .Where(p => !ProjectInspector.ReferencesCoverletCollector(p))
            .ToList();

        if (needing.Count == 0)
        {
            return new CoverletInjectionResult();
        }

        var packagesProps = FindPackagesProps(worktreePath);
        var centrallyManaged = packagesProps is not null && IsCentralManagementEnabled(packagesProps);

        var names = new List<string>();
        var files = new List<string>();
        foreach (var project in needing)
        {
            AddPackageReference(project, centrallyManaged ? null : version);
            names.Add(Path.GetFileNameWithoutExtension(project));
            files.Add(project);
        }

        if (centrallyManaged && EnsurePackageVersion(packagesProps!, version))
        {
            files.Add(packagesProps!);
        }

        return new CoverletInjectionResult { ProjectNames = names, ModifiedFiles = files };
    }

    /// <summary>
    /// Undo what <see cref="Ensure"/> added: remove the coverlet.collector PackageReference (and
    /// any PackageVersion we added) from the given files, leaving every other element intact.
    /// Best-effort and surgical — only the exact elements we inserted are removed, so unrelated
    /// (and uncommitted) edits to the same file are preserved.
    /// </summary>
    public void Revert(IEnumerable<string> modifiedFiles)
    {
        foreach (var file in modifiedFiles)
        {
            try
            {
                if (!File.Exists(file))
                {
                    continue;
                }

                var doc = XDocument.Load(file);
                // Drop the references we added (PackageReference in csproj, PackageVersion in CPM props).
                var added = doc.Descendants()
                    .Where(e => (e.Name.LocalName == "PackageReference" || e.Name.LocalName == "PackageVersion")
                        && string.Equals((string?)e.Attribute("Include"), Package, StringComparison.OrdinalIgnoreCase))
                    .ToList();

                foreach (var element in added)
                {
                    var parent = element.Parent;
                    element.Remove();
                    // Remove the now-empty ItemGroup we created to hold the reference.
                    if (parent is { Name.LocalName: "ItemGroup" } && !parent.Elements().Any())
                    {
                        parent.Remove();
                    }
                }

                if (added.Count > 0)
                {
                    doc.Save(file);
                }
            }
            catch
            {
                // Best-effort cleanup: never let a revert failure break the run.
            }
        }
    }

    private static void AddPackageReference(string csprojPath, string? version)
    {
        var doc = XDocument.Load(csprojPath);
        var project = doc.Root!;

        var reference = new XElement("PackageReference", new XAttribute("Include", Package));
        if (version is not null)
        {
            reference.SetAttributeValue("Version", version);
        }
        // The collector is a dev-only asset.
        reference.SetAttributeValue("PrivateAssets", "all");

        project.Add(new XElement("ItemGroup", reference));
        doc.Save(csprojPath);
    }

    /// <summary>Add the coverlet PackageVersion to a CPM props file. Returns true if it edited the file.</summary>
    private static bool EnsurePackageVersion(string packagesPropsPath, string version)
    {
        var doc = XDocument.Load(packagesPropsPath);
        var project = doc.Root!;

        var exists = project.Descendants("PackageVersion")
            .Any(e => string.Equals((string?)e.Attribute("Include"), Package, StringComparison.OrdinalIgnoreCase));
        if (exists)
        {
            return false;
        }

        var itemGroup = project.Elements("ItemGroup").FirstOrDefault(g => g.Elements("PackageVersion").Any());
        if (itemGroup is null)
        {
            itemGroup = new XElement("ItemGroup");
            project.Add(itemGroup);
        }

        itemGroup.Add(new XElement("PackageVersion",
            new XAttribute("Include", Package),
            new XAttribute("Version", version)));
        doc.Save(packagesPropsPath);
        return true;
    }

    private static string? FindPackagesProps(string worktreePath)
    {
        // Central package management lives at the repository (worktree) root.
        var candidate = Path.Combine(worktreePath, "Directory.Packages.props");
        return File.Exists(candidate) ? candidate : null;
    }

    private static bool IsCentralManagementEnabled(string packagesPropsPath)
    {
        try
        {
            var doc = XDocument.Load(packagesPropsPath);
            var flag = doc.Descendants("ManagePackageVersionsCentrally").FirstOrDefault()?.Value;
            // Default is enabled when the file exists, unless explicitly turned off.
            return !string.Equals(flag, "false", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return true;
        }
    }
}
