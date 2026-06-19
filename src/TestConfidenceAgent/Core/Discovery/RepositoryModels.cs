namespace TestConfidenceAgent.Core.Discovery;

/// <summary>The technology stack detected inside a repository.</summary>
public enum ProjectKind
{
    /// <summary>A .NET solution or project (instrumented with Stryker.NET).</summary>
    DotNet,

    /// <summary>A JavaScript/TypeScript project (instrumented with Stryker-JS).</summary>
    JavaScript,
}

/// <summary>The detected test framework used for the baseline run.</summary>
public enum TestFramework
{
    Unknown,
    DotNet,
    Vitest,
    Jest,
}

/// <summary>A single instrumentable project found within a repository.</summary>
public sealed record DetectedProject
{
    public required ProjectKind Kind { get; init; }

    /// <summary>The primary entry point: a .sln/.slnx path for .NET, or a package.json directory for JS.</summary>
    public required string Path { get; init; }

    /// <summary>Detected baseline test framework.</summary>
    public TestFramework TestFramework { get; init; } = TestFramework.Unknown;

    /// <summary>Human-readable display name.</summary>
    public required string Name { get; init; }
}

/// <summary>A git repository discovered under the scan root, plus the projects it contains.</summary>
public sealed record DiscoveredRepository
{
    /// <summary>Absolute path to the repository working directory (the parent of its .git directory).</summary>
    public required string Path { get; init; }

    /// <summary>Path relative to the scan root, used for display and output folder naming.</summary>
    public required string RelativePath { get; init; }

    /// <summary>A filesystem-safe slug derived from the relative path, used for output subfolders.</summary>
    public required string Slug { get; init; }

    /// <summary>Projects detected inside the repository.</summary>
    public IReadOnlyList<DetectedProject> Projects { get; init; } = [];

    public bool HasInstrumentableProjects => Projects.Count > 0;
}
