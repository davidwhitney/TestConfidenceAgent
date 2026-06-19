using TestConfidenceAgent.Core.Testing;

namespace TestConfidenceAgent.Tests;

public sealed class CoverletInjectorTests
{
    private static string WriteTestProject(string dir, string content)
    {
        var projDir = Path.Combine(dir, "tests", "X.Tests");
        Directory.CreateDirectory(projDir);
        var path = Path.Combine(projDir, "X.Tests.csproj");
        File.WriteAllText(path, content);
        return path;
    }

    [Fact]
    public void Injects_versioned_reference_when_not_centrally_managed()
    {
        var root = TestFactory.NewTempDir();
        var proj = WriteTestProject(root,
            "<Project Sdk=\"Microsoft.NET.Sdk\"><ItemGroup>" +
            "<PackageReference Include=\"Microsoft.NET.Test.Sdk\" Version=\"17.0.0\" /></ItemGroup></Project>");

        var injected = new CoverletInjector().Ensure(root, "10.0.1");

        Assert.Equal(["X.Tests"], injected);
        var text = File.ReadAllText(proj);
        Assert.Contains("coverlet.collector", text);
        Assert.Contains("Version=\"10.0.1\"", text);
        // Detection should now report it as referenced.
        Assert.True(ProjectInspector.ReferencesCoverletCollector(proj));
    }

    [Fact]
    public void Injects_versionless_reference_and_package_version_under_cpm()
    {
        var root = TestFactory.NewTempDir();
        File.WriteAllText(Path.Combine(root, "Directory.Packages.props"),
            "<Project><PropertyGroup><ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally></PropertyGroup>" +
            "<ItemGroup><PackageVersion Include=\"xunit\" Version=\"2.9.0\" /></ItemGroup></Project>");
        var proj = WriteTestProject(root,
            "<Project Sdk=\"Microsoft.NET.Sdk\"><ItemGroup>" +
            "<PackageReference Include=\"Microsoft.NET.Test.Sdk\" /></ItemGroup></Project>");

        var injected = new CoverletInjector().Ensure(root, "10.0.1");

        Assert.Equal(["X.Tests"], injected);
        var projText = File.ReadAllText(proj);
        Assert.Contains("coverlet.collector", projText);
        Assert.DoesNotContain("Version=", projText.Split("coverlet.collector")[1].Split('>')[0]); // version-less reference
        var propsText = File.ReadAllText(Path.Combine(root, "Directory.Packages.props"));
        Assert.Contains("PackageVersion", propsText);
        Assert.Contains("coverlet.collector", propsText);
        Assert.Contains("10.0.1", propsText);
    }

    [Fact]
    public void No_op_when_already_referenced()
    {
        var root = TestFactory.NewTempDir();
        WriteTestProject(root,
            "<Project Sdk=\"Microsoft.NET.Sdk\"><ItemGroup>" +
            "<PackageReference Include=\"coverlet.collector\" Version=\"6.0.0\" /></ItemGroup></Project>");

        var injected = new CoverletInjector().Ensure(root, "10.0.1");

        Assert.Empty(injected);
    }
}
