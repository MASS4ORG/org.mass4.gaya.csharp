namespace Gaya.CSharp;

/// <summary>
/// The tasks of a .NET workspace: build and test its solution or project, and run each of its applications. The first
/// application is the default run task. A folder that is not a .NET workspace has none.
/// </summary>
/// <param name="preferences">Names the dotnet executable to start.</param>
internal sealed class DotnetTaskProvider(CSharpPreferences preferences) : ITaskProvider
{
    /// <summary>The id of the build task.</summary>
    public const string BuildId = "dotnet.build";

    /// <summary>The id of the test task.</summary>
    public const string TestId = "dotnet.test";

    /// <summary>The start of the id of a run task, followed by the project file's name.</summary>
    public const string RunPrefix = "dotnet.run:";

    /// <summary>The start of the id of a task that builds one project, followed by the project file's path from the folder.</summary>
    public const string BuildProjectPrefix = "dotnet.build:";

    /// <inheritdoc />
    public string Id => "gaya.csharp.dotnet";

    /// <inheritdoc />
    public Task<IReadOnlyList<WorkspaceTask>> GetTasksAsync(IWorkspaceContext workspace, CancellationToken cancellation) =>
        Task.Run(() => Tasks(workspace), cancellation);

    IReadOnlyList<WorkspaceTask> Tasks(IWorkspaceContext workspace)
    {
        if (workspace.RootPath is not { } root || !Directory.Exists(root) || Target(workspace, root) is not { } target)
        {
            return [];
        }

        var name = Path.GetFileName(target);
        List<WorkspaceTask> tasks =
        [
            new(BuildId, $"dotnet build {name}", WorkspaceTaskGroup.Build, Launch(root, "build", target), true),
            new(TestId, $"dotnet test {name}", WorkspaceTaskGroup.Test, Launch(root, "test", target), true),
        ];
        var projects = DotnetProjects.Runnable(target);
        tasks.AddRange(projects.Select((project, index) => new WorkspaceTask(
            RunPrefix + Path.GetRelativePath(root, project),
            $"dotnet run {Path.GetFileNameWithoutExtension(project)}",
            WorkspaceTaskGroup.Run, Launch(root, "run", "--project", project), index == 0)));
        tasks.AddRange(projects.Select(project => new WorkspaceTask(
            BuildProjectPrefix + Path.GetRelativePath(root, project),
            $"dotnet build {Path.GetFileNameWithoutExtension(project)}",
            WorkspaceTaskGroup.Build, Launch(root, "build", project))));
        return tasks;
    }

    // The solution the workspace published wins; a folder nobody opened as a workspace still has its own files.
    internal static string? Target(IWorkspaceContext workspace, string root) =>
        workspace.Properties.TryGetValue(WorkspaceProperties.DotnetSolution, out var published)
        && Path.IsPathFullyQualified(published) && File.Exists(published)
            ? published
            : DotnetProjects.FirstTarget(root);

    ProcessLaunch Launch(string root, params string[] arguments) =>
        new(string.IsNullOrWhiteSpace(preferences.DotnetPath) ? "dotnet" : preferences.DotnetPath, arguments, root, null);
}
