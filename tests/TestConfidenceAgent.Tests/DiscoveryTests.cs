using TestConfidenceAgent.Core.Discovery;

namespace TestConfidenceAgent.Tests;

public sealed class GlobScopeTests
{
    [Fact]
    public void Default_scope_includes_root()
    {
        Assert.True(GlobScope.Default.Matches("."));
    }

    [Theory]
    [InlineData("team-a/svc1", true)]
    [InlineData("team-b/svc2", true)]
    public void Star_star_matches_nested_paths(string path, bool expected)
    {
        Assert.Equal(expected, GlobScope.Default.Matches(path));
    }

    [Fact]
    public void Narrowing_glob_excludes_non_matching_repo()
    {
        var scope = new GlobScope(["team-a/**"], []);
        Assert.True(scope.Matches("team-a/svc1"));
        Assert.False(scope.Matches("team-b/svc2"));
        // A narrowing glob should not pull in the root.
        Assert.False(scope.Matches("."));
    }

    [Fact]
    public void Exclude_pattern_removes_match()
    {
        var scope = new GlobScope(["**"], ["**/node_modules/**"]);
        Assert.False(scope.Matches("app/node_modules/pkg"));
        Assert.True(scope.Matches("app/src"));
    }
}

public sealed class ProjectDetectorTests
{
    [Fact]
    public void Detects_solution_over_loose_csproj()
    {
        var dir = TestFactory.NewTempDir();
        File.WriteAllText(Path.Combine(dir, "My.sln"), "Microsoft Visual Studio Solution File");
        File.WriteAllText(Path.Combine(dir, "My.csproj"), "<Project></Project>");

        var projects = new ProjectDetector(TestFactory.Options()).Detect(dir);

        var dotnet = Assert.Single(projects);
        Assert.Equal(ProjectKind.DotNet, dotnet.Kind);
        Assert.EndsWith("My.sln", dotnet.Path);
    }

    [Fact]
    public void Detects_loose_csproj_when_no_solution()
    {
        var dir = TestFactory.NewTempDir();
        File.WriteAllText(Path.Combine(dir, "My.csproj"), "<Project></Project>");

        var projects = new ProjectDetector(TestFactory.Options()).Detect(dir);

        var dotnet = Assert.Single(projects);
        Assert.Equal(dir, dotnet.Path);
    }

    [Theory]
    [InlineData("{\"devDependencies\":{\"vitest\":\"^1\"}}", TestFramework.Vitest)]
    [InlineData("{\"devDependencies\":{\"jest\":\"^29\"}}", TestFramework.Jest)]
    [InlineData("{\"scripts\":{\"test\":\"vitest run\"}}", TestFramework.Vitest)]
    [InlineData("{\"dependencies\":{\"left-pad\":\"^1\"}}", TestFramework.Unknown)]
    public void Detects_js_framework(string packageJson, TestFramework expected)
    {
        var dir = TestFactory.NewTempDir();
        var path = Path.Combine(dir, "package.json");
        File.WriteAllText(path, packageJson);

        Assert.Equal(expected, ProjectDetector.DetectJsTestFramework(path));
    }
}

public sealed class ProjectInspectorTests
{
    [Fact]
    public void Detects_coverlet_in_project_file()
    {
        var dir = TestFactory.NewTempDir();
        var csproj = Path.Combine(dir, "X.Tests.csproj");
        File.WriteAllText(csproj, "<Project><ItemGroup><PackageReference Include=\"coverlet.collector\" Version=\"6.0.0\"/></ItemGroup></Project>");

        Assert.True(TestConfidenceAgent.Core.Testing.ProjectInspector.ReferencesCoverletCollector(csproj));
    }

    [Fact]
    public void Detects_coverlet_in_ancestor_directory_build_props()
    {
        var root = TestFactory.NewTempDir();
        File.WriteAllText(Path.Combine(root, "Directory.Build.props"),
            "<Project><ItemGroup><PackageReference Include=\"coverlet.collector\"/></ItemGroup></Project>");
        var projDir = Path.Combine(root, "tests", "X.Tests");
        Directory.CreateDirectory(projDir);
        var csproj = Path.Combine(projDir, "X.Tests.csproj");
        File.WriteAllText(csproj, "<Project></Project>");

        Assert.True(TestConfidenceAgent.Core.Testing.ProjectInspector.ReferencesCoverletCollector(csproj));
    }

    [Fact]
    public void Absent_coverlet_is_detected_as_false()
    {
        var dir = TestFactory.NewTempDir();
        var csproj = Path.Combine(dir, "X.Tests.csproj");
        File.WriteAllText(csproj, "<Project><ItemGroup><PackageReference Include=\"xunit\"/></ItemGroup></Project>");

        Assert.False(TestConfidenceAgent.Core.Testing.ProjectInspector.ReferencesCoverletCollector(csproj));
    }

    [Fact]
    public void IsTestProject_requires_a_test_host_not_just_the_name()
    {
        var dir = TestFactory.NewTempDir();

        // A runnable test project (references the test SDK) → yes.
        var real = Path.Combine(dir, "Foo.Tests.csproj");
        File.WriteAllText(real, "<Project><ItemGroup><PackageReference Include=\"Microsoft.NET.Test.Sdk\" Version=\"17.0.0\"/></ItemGroup></Project>");
        Assert.True(TestConfidenceAgent.Core.Testing.ProjectInspector.IsTestProject(real));

        // Test-support libraries named like tests but with no test host → no.
        foreach (var name in new[] { "Foo.TestUtilities.csproj", "Foo.Tests.Shared.csproj", "Foo.TestData.csproj" })
        {
            var helper = Path.Combine(dir, name);
            File.WriteAllText(helper, "<Project><ItemGroup><PackageReference Include=\"xunit.v3.extensibility.core\" Version=\"3.0.0\"/></ItemGroup></Project>");
            Assert.False(TestConfidenceAgent.Core.Testing.ProjectInspector.IsTestProject(helper), name);
        }
    }
}

public sealed class RepositoryScannerTests
{
    [Fact]
    public void Finds_nested_repositories_and_prunes_build_dirs()
    {
        var root = TestFactory.NewTempDir();
        // repo at a/b
        var repo = Path.Combine(root, "a", "b");
        Directory.CreateDirectory(Path.Combine(repo, ".git"));
        File.WriteAllText(Path.Combine(repo, "X.sln"), "sln");
        // a csproj buried under obj should be pruned and not affect detection root
        Directory.CreateDirectory(Path.Combine(repo, "obj"));
        File.WriteAllText(Path.Combine(repo, "obj", "Junk.csproj"), "<Project/>");

        var scanner = new RepositoryScanner(new ProjectDetector(TestFactory.Options()));
        var repos = scanner.Scan(root);

        var found = Assert.Single(repos);
        Assert.Equal("a/b", found.RelativePath);
        Assert.Equal("a_b", found.Slug);
        Assert.Equal(ProjectKind.DotNet, Assert.Single(found.Projects).Kind);
    }

    [Fact]
    public void Slugify_maps_root_to_root()
    {
        Assert.Equal("root", RepositoryScanner.Slugify("."));
        Assert.Equal("a_b_c", RepositoryScanner.Slugify("a/b/c"));
    }
}
