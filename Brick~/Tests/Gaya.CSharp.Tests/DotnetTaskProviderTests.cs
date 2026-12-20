using Gaya.Sdk;
using Xunit;

namespace Gaya.CSharp.Tests;

/// <summary>A .NET workspace offers build, test, and a run and a build task per application; other folders offer nothing.</summary>
public sealed class DotnetTaskProviderTests : IDisposable
{
    const string Library = "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup></Project>";

    readonly string root = Path.Combine(Path.GetTempPath(), $"gaya-dotnet-tasks-{Guid.NewGuid():N}");
    readonly CSharpPreferences preferences = new();
    readonly Workspace workspace = new();

    public DotnetTaskProviderTests()
    {
        Directory.CreateDirectory(root);
        workspace.RootPath = root;
    }

    public void Dispose() => Directory.Delete(root, true);

    string Write(string relative, string text = "")
    {
        var path = Path.GetFullPath(Path.Combine(root, relative));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    static string Exe(string type = "Exe") =>
        $"<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><OutputType>{type}</OutputType></PropertyGroup></Project>";

    Task<IReadOnlyList<WorkspaceTask>> Tasks() =>
        new DotnetTaskProvider(preferences).GetTasksAsync(workspace, TestContext.Current.CancellationToken);

    /// <summary>A solution gives a default build, a default test and a run task per application, the first being default.</summary>
    [Fact]
    public async Task ASolutionOffersBuildTestAndRunTasks()
    {
        var solution = Write("App.slnx", "<Solution><Project Path=\"Lib/Lib.csproj\" /><Project Path=\"Web/Web.csproj\" />"
            + "<Project Path=\"Tool\\Tool.csproj\" /></Solution>");
        Write("Lib/Lib.csproj", Library);
        var web = Write("Web/Web.csproj", Exe());
        var tool = Write("Tool/Tool.csproj", Exe("WinExe"));

        var tasks = await Tasks();

        Assert.Equal(["dotnet.build", "dotnet.test", $"dotnet.run:{Path.Combine("Web", "Web.csproj")}",
            $"dotnet.run:{Path.Combine("Tool", "Tool.csproj")}", $"dotnet.build:{Path.Combine("Web", "Web.csproj")}",
            $"dotnet.build:{Path.Combine("Tool", "Tool.csproj")}"], tasks.Select(static task => task.Id));
        var build = tasks[0];
        Assert.Equal(WorkspaceTaskGroup.Build, build.Group);
        Assert.True(build.IsDefault);
        Assert.Equal("dotnet", build.Launch.FileName);
        Assert.Equal(["build", solution], build.Launch.Arguments);
        Assert.Equal(root, build.Launch.WorkingDirectory);
        Assert.Equal("dotnet build App.slnx", build.Label);
        Assert.Equal((WorkspaceTaskGroup.Test, true), (tasks[1].Group, tasks[1].IsDefault));
        Assert.Equal(["test", solution], tasks[1].Launch.Arguments);
        Assert.Equal((WorkspaceTaskGroup.Run, true), (tasks[2].Group, tasks[2].IsDefault));
        Assert.Equal(["run", "--project", web], tasks[2].Launch.Arguments);
        Assert.Equal("dotnet run Web", tasks[2].Label);
        Assert.False(tasks[3].IsDefault);
        Assert.Equal(["run", "--project", tool], tasks[3].Launch.Arguments);
        Assert.Equal((WorkspaceTaskGroup.Build, false), (tasks[4].Group, tasks[4].IsDefault));
        Assert.Equal(["build", web], tasks[4].Launch.Arguments);
        Assert.Equal("dotnet build Web", tasks[4].Label);
        Assert.Equal(["build", tool], tasks[5].Launch.Arguments);
        Assert.All(tasks, task => Assert.Equal(root, task.Launch.WorkingDirectory));
    }

    /// <summary>A classic solution file lists its projects the same way.</summary>
    [Fact]
    public async Task AClassicSolutionListsItsProjects()
    {
        Write("App.sln", """
            Microsoft Visual Studio Solution File, Format Version 12.00
            Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "Lib", "Lib\Lib.csproj", "{1}"
            EndProject
            Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "Cli", "Cli\Cli.csproj", "{2}"
            EndProject
            Project("{2150E333-8FDC-42A3-9474-1A3956D46DE8}") = "Items", "Items", "{3}"
            EndProject
            """);
        Write("Lib/Lib.csproj", Library);
        Write("Cli/Cli.csproj", Exe());

        var tasks = await Tasks();

        Assert.Equal(["dotnet.build", "dotnet.test", $"dotnet.run:{Path.Combine("Cli", "Cli.csproj")}",
            $"dotnet.build:{Path.Combine("Cli", "Cli.csproj")}"], tasks.Select(static task => task.Id));
    }

    /// <summary>A lone project is built, tested and, when it is an application, run.</summary>
    [Fact]
    public async Task AProjectWithoutASolutionIsTheTarget()
    {
        var project = Write("Game.csproj", Exe());

        var tasks = await Tasks();

        Assert.Equal(4, tasks.Count);
        Assert.Equal(["build", project], tasks[0].Launch.Arguments);
        Assert.Equal(["run", "--project", project], tasks[2].Launch.Arguments);
        Assert.Equal("dotnet run Game", tasks[2].Label);
    }

    /// <summary>A library has no run task, but is still built and tested.</summary>
    [Fact]
    public async Task ALibraryOffersNoRunTask()
    {
        Write("Lib.csproj", Library);

        var tasks = await Tasks();

        Assert.Equal([WorkspaceTaskGroup.Build, WorkspaceTaskGroup.Test], tasks.Select(static task => task.Group));
    }

    /// <summary>The solution the workspace published is the target, wherever it is.</summary>
    [Fact]
    public async Task ThePublishedSolutionWins()
    {
        Write("Other.slnx", "<Solution />");
        var published = Write("generated/Project.slnx", "<Solution><Project Path=\"Game.csproj\" /></Solution>");
        Write("generated/Game.csproj", Exe());
        workspace.Properties = new Dictionary<string, string> { [WorkspaceProperties.DotnetSolution] = published };

        var tasks = await Tasks();

        Assert.Equal(["build", published], tasks[0].Launch.Arguments);
        Assert.Equal(4, tasks.Count);
    }

    /// <summary>A published solution that is gone falls back to the folder's own files.</summary>
    [Fact]
    public async Task AMissingPublishedSolutionFallsBackToTheFolder()
    {
        var solution = Write("App.slnx", "<Solution />");
        workspace.Properties = new Dictionary<string, string>
        {
            [WorkspaceProperties.DotnetSolution] = Path.Combine(root, "gone", "Gone.slnx"),
        };

        var tasks = await Tasks();

        Assert.Equal(["build", solution], tasks[0].Launch.Arguments);
    }

    /// <summary>The dotnet executable of the C# settings is the one started.</summary>
    [Fact]
    public async Task TheConfiguredDotnetIsUsed()
    {
        Write("App.slnx", "<Solution />");
        preferences.DotnetPath = Path.Combine(root, "sdk", "dotnet");

        var tasks = await Tasks();

        Assert.All(tasks, task => Assert.Equal(preferences.DotnetPath, task.Launch.FileName));
    }

    /// <summary>A folder that is not .NET, no folder and a missing folder offer nothing.</summary>
    [Fact]
    public async Task OtherFoldersOfferNothing()
    {
        Write("notes.md", "text");
        Write("deep/App.csproj", Exe());
        Assert.Empty(await Tasks());

        workspace.RootPath = null;
        Assert.Empty(await Tasks());

        workspace.RootPath = Path.Combine(root, "missing");
        Assert.Empty(await Tasks());
    }

    /// <summary>An application is told by its output type or its web and worker SDK, and nothing else.</summary>
    [Theory]
    [InlineData("<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><OutputType>Exe</OutputType></PropertyGroup></Project>", true)]
    [InlineData("<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><OutputType> winexe </OutputType></PropertyGroup></Project>", true)]
    [InlineData("<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><OutputType>Library</OutputType></PropertyGroup></Project>", false)]
    [InlineData("<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup /></Project>", false)]
    [InlineData("<Project Sdk=\"Microsoft.NET.Sdk.Web\"><PropertyGroup /></Project>", true)]
    [InlineData("<Project Sdk=\"Microsoft.NET.Sdk.Worker\"><PropertyGroup /></Project>", true)]
    [InlineData("<Project Sdk=\"Microsoft.NET.Sdk.Web\"><PropertyGroup><OutputType>Library</OutputType></PropertyGroup></Project>", false)]
    [InlineData("<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><OutputType Condition=\"'$(Debug)' == 'true'\">Exe</OutputType></PropertyGroup></Project>", true)]
    [InlineData("not xml", false)]
    public void IsRunnableReadsTheProject(string text, bool expected) =>
        Assert.Equal(expected, DotnetProjects.IsRunnable(Write("Probe.csproj", text)));

    /// <summary>A project that does not exist is not an application.</summary>
    [Fact]
    public void AMissingProjectIsNotRunnable() =>
        Assert.False(DotnetProjects.IsRunnable(Path.Combine(root, "Missing.csproj")));

    /// <summary>A project a solution names but that is gone, and a repeated one, are listed at most once and only if present.</summary>
    [Fact]
    public void ListedProjectsMustExistAndAreNotRepeated()
    {
        var app = Write("App/App.csproj", Exe());
        var solution = Write("App.slnx", "<Solution><Project Path=\"App/App.csproj\" /><Project Path=\"App/App.csproj\" />"
            + "<Project Path=\"Gone/Gone.csproj\" /><Project Path=\"Docs/readme.md\" /></Solution>");

        Assert.Equal([app], DotnetProjects.Runnable(solution));
        Assert.Empty(DotnetProjects.Runnable(Path.Combine(root, "Absent.slnx")));
        Assert.Equal([app], DotnetProjects.Runnable(app));
        Assert.Empty(DotnetProjects.Runnable(Write("broken.slnx", "<Solution>")));
    }

    /// <summary>The provider has a stable id, and a cancelled lookup is cancelled.</summary>
    [Fact]
    public async Task TheProviderIsIdentifiedAndHonoursCancellation()
    {
        var provider = new DotnetTaskProvider(preferences);
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        Assert.Equal("gaya.csharp.dotnet", provider.Id);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => provider.GetTasksAsync(workspace, cancelled.Token));
    }

    sealed class Workspace : IWorkspaceContext
    {
        public string? RootPath { get; set; }
        public IReadOnlyDictionary<string, string> Properties { get; set; } = new Dictionary<string, string>();
        public event Action? Changed { add { } remove { } }
    }
}
