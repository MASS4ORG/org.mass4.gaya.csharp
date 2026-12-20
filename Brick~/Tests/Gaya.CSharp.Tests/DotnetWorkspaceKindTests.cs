using Gaya.Sdk;
using Xunit;

namespace Gaya.CSharp.Tests;

/// <summary>The .NET kind recognizes folders with a solution or project and publishes the solution to the C# tooling.</summary>
public sealed class DotnetWorkspaceKindTests : IDisposable
{
    readonly string root = Path.Combine(Path.GetTempPath(), $"gaya-dotnet-{Guid.NewGuid():N}");
    readonly Context context = new();
    readonly DotnetWorkspaceKind kind;

    public DotnetWorkspaceKindTests()
    {
        Directory.CreateDirectory(root);
        kind = new DotnetWorkspaceKind(context);
    }

    public void Dispose() => Directory.Delete(root, true);

    string Touch(string relative)
    {
        var path = Path.GetFullPath(Path.Combine(root, relative));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "");
        return path;
    }

    /// <summary>A solution file scores 50, a project alone 40, and anything else nothing.</summary>
    [Theory]
    [InlineData("App.slnx", 50)]
    [InlineData("App.sln", 50)]
    [InlineData("App.csproj", 40)]
    [InlineData("deep/App.slnx", 0)]
    [InlineData("deep/App.csproj", 0)]
    [InlineData("readme.md", 0)]
    public void DetectScoresTheTopLevelFiles(string file, int expected)
    {
        Touch(file);

        Assert.Equal(expected, kind.Detect(root));
    }

    /// <summary>A solution outranks a project in the same folder, and a missing folder scores nothing.</summary>
    [Fact]
    public void DetectPrefersSolutionsAndIgnoresMissingFolders()
    {
        Touch("App.csproj");
        Touch("App.sln");

        Assert.Equal(50, kind.Detect(root));
        Assert.Equal(0, kind.Detect(Path.Combine(root, "missing")));
        Assert.Equal("gaya.dotnet", kind.Id);
        Assert.Equal(".NET", kind.DisplayName);
    }

    /// <summary>The kind gives its window to any other kind.</summary>
    [Fact]
    public void HandsOverToAnyKind() => Assert.True(kind.CanHandOver(new DotnetWorkspaceKind(context)));

    /// <summary>The solution the user named is the one published, even when the folder has others.</summary>
    [Fact]
    public void OpenPublishesTheNamedSolution()
    {
        Touch("A.slnx");
        var named = Touch("B.sln");

        kind.Open(new WorkspaceOpenRequest(root, named));

        Assert.Equal(root, context.RootPath);
        Assert.Equal(named, context.Properties[WorkspaceProperties.DotnetSolution]);
    }

    /// <summary>Without a named solution the first slnx wins, then the first sln, then the first project.</summary>
    [Fact]
    public void OpenFallsBackFromSlnxToSlnToProject()
    {
        var project = Touch("b.csproj");
        Touch("a.csproj");

        kind.Open(new WorkspaceOpenRequest(root));
        Assert.Equal(Path.Combine(root, "a.csproj"), context.Properties[WorkspaceProperties.DotnetSolution]);

        var sln = Touch("z.sln");
        kind.Open(new WorkspaceOpenRequest(root));
        Assert.Equal(sln, context.Properties[WorkspaceProperties.DotnetSolution]);

        var slnx = Touch("y.slnx");
        kind.Open(new WorkspaceOpenRequest(root, project));
        Assert.Equal(slnx, context.Properties[WorkspaceProperties.DotnetSolution]);
    }

    /// <summary>A folder with no .NET file publishes the folder without a solution.</summary>
    [Fact]
    public void OpenWithNothingToPublishSetsNoSolution()
    {
        kind.Open(new WorkspaceOpenRequest(root));

        Assert.Equal(root, context.RootPath);
        Assert.Empty(context.Properties);
    }

    /// <summary>A context that cannot be written is left alone.</summary>
    [Fact]
    public void OpenIgnoresAReadOnlyContext() =>
        new DotnetWorkspaceKind(new ReadOnlyContext()).Open(new WorkspaceOpenRequest(root));

    sealed class Context : IWorkspaceContext, IWorkspaceContextWriter
    {
        public string? RootPath { get; private set; }
        public IReadOnlyDictionary<string, string> Properties { get; private set; } = new Dictionary<string, string>();
        public event Action? Changed { add { } remove { } }

        public void Set(string? root, IReadOnlyDictionary<string, string> properties)
        {
            RootPath = root;
            Properties = properties;
        }
    }

    sealed class ReadOnlyContext : IWorkspaceContext
    {
        public string? RootPath => null;
        public IReadOnlyDictionary<string, string> Properties { get; } = new Dictionary<string, string>();
        public event Action? Changed { add { } remove { } }
    }
}
