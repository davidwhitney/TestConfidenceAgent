using System.Xml.Linq;

namespace TestConfidenceAgent.Core.Testing;

/// <summary>
/// Injects <c>coverlet.collector</c> into test projects that lack it, so a baseline run
/// produces code coverage. This only ever edits files inside the disposable git worktree,
/// never the developer's repository. Handles Central Package Management (CPM): when a
/// <c>Directory.Packages.props</c> is in effect, the package version is added there and the
/// reference is emitted without a version (as CPM requires).
/// </summary>
public sealed class CoverletInjector
{
    private const string Package = "coverlet.collector";

    /// <summary>
    /// Ensure every test project under <paramref name="worktreePath"/> references
    /// coverlet.collector, returning the names of the projects that were modified.
    /// </summary>
    public IReadOnlyList<string> Ensure(string worktreePath, string version)
    {
        var needing = ProjectInspector.EnumerateCsproj(worktreePath)
            .Where(ProjectInspector.IsTestProject)
            .Where(p => !ProjectInspector.ReferencesCoverletCollector(p))
            .ToList();

        if (needing.Count == 0)
        {
            return [];
        }

        var packagesProps = FindPackagesProps(worktreePath);
        var centrallyManaged = packagesProps is not null && IsCentralManagementEnabled(packagesProps);

        var injected = new List<string>();
        foreach (var project in needing)
        {
            AddPackageReference(project, centrallyManaged ? null : version);
            injected.Add(Path.GetFileNameWithoutExtension(project));
        }

        if (centrallyManaged)
        {
            EnsurePackageVersion(packagesProps!, version);
        }

        return injected;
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

    private static void EnsurePackageVersion(string packagesPropsPath, string version)
    {
        var doc = XDocument.Load(packagesPropsPath);
        var project = doc.Root!;

        var exists = project.Descendants("PackageVersion")
            .Any(e => string.Equals((string?)e.Attribute("Include"), Package, StringComparison.OrdinalIgnoreCase));
        if (exists)
        {
            return;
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
