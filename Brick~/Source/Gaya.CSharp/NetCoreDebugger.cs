namespace Gaya.CSharp;

/// <summary>The managed .NET debugger: it starts netcoredbg and offers a launch configuration for every application of the
/// workspace that builds the project first.</summary>
/// <param name="preferences">Names the dotnet and debugger executables.</param>
/// <param name="installer">Downloads netcoredbg when no path is configured.</param>
internal sealed class NetCoreDebugger(CSharpPreferences preferences, ToolInstaller installer)
    : DebugAdapterDefinition, IDebugConfigurationSource
{
    (string Dotnet, DotnetTargets Targets)? targets;

    /// <inheritdoc />
    public override string Id => "coreclr";
    /// <inheritdoc />
    public override string DisplayName => "C# debugger";
    /// <inheritdoc />
    public override IReadOnlyList<string> LanguageIds => ["csharp"];
    /// <inheritdoc />
    public override IReadOnlyList<DebugConfigurationTemplate> Templates =>
    [
        new(".NET launch", "launch", new JsonObject { ["type"] = "coreclr", ["request"] = "launch", ["program"] = "${workspaceFolder}/bin/Debug/<target>.dll", ["cwd"] = "${workspaceFolder}" }),
        new(".NET attach", "attach", new JsonObject { ["type"] = "coreclr", ["request"] = "attach", ["processId"] = "${command:pickProcess}" })
    ];

    /// <inheritdoc />
    public async Task<IReadOnlyList<DebugConfigurationTemplate>> GetConfigurationsAsync(
        DebugAdapterContext context, CancellationToken cancellation)
    {
        if (context.Workspace.RootPath is not { } root || !Directory.Exists(root)
            || DotnetTaskProvider.Target(context.Workspace, root) is not { } target)
        {
            return [];
        }

        var targets = Targets();
        var configurations = new List<DebugConfigurationTemplate>();
        foreach (var project in DotnetProjects.Runnable(target))
        {
            try
            {
                if (await targets.TargetPathAsync(project, cancellation) is { } program)
                {
                    configurations.Add(Launch(root, project, program));
                }
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                context.Logger.LogWarning("Could not find what {Project} builds: {Reason}", project, error.Message);
            }
        }

        return configurations;
    }

    DotnetTargets Targets() => targets is { } known && known.Dotnet == Dotnet ? known.Targets : Create();

    DotnetTargets Create()
    {
        var created = new DotnetTargets(Dotnet);
        targets = (Dotnet, created);
        return created;
    }

    string Dotnet => string.IsNullOrWhiteSpace(preferences.DotnetPath) ? "dotnet" : preferences.DotnetPath;

    static DebugConfigurationTemplate Launch(string root, string project, string program)
    {
        var name = Path.GetFileNameWithoutExtension(project);
        return new DebugConfigurationTemplate(name, "launch", new JsonObject
        {
            ["name"] = name,
            ["type"] = "coreclr",
            ["request"] = "launch",
            ["program"] = program,
            ["cwd"] = Path.GetDirectoryName(project),
            ["stopAtEntry"] = false,
            ["preLaunchTask"] = DotnetTaskProvider.BuildProjectPrefix + Path.GetRelativePath(root, project),
        });
    }

    /// <inheritdoc />
    public override async Task<ProcessLaunch?> ResolveAsync(DebugAdapterContext context, CancellationToken cancellation)
    {
        try
        {
            var release = ToolReleases.Debugger();
            if (release is null && string.IsNullOrWhiteSpace(preferences.DebuggerPath))
            {
                context.Logger.LogWarning(
                    "No managed C# debugger supports this platform; set a debugger executable in C# settings.");
                return null;
            }

            var path = await DotRushServer.ResolvePathAsync(preferences.DebuggerPath, release ?? ToolReleases.DotRush,
                installer, context.Logger, cancellation);
            return new ProcessLaunch(path, ["--interpreter=vscode"], context.Workspace.RootPath, null);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            context.Logger.LogWarning("Could not start the C# debugger: {Reason}", error.Message);
            return null;
        }
    }
}
