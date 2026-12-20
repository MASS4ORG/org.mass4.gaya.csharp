using System.Diagnostics;

namespace Gaya.CSharp;

internal sealed partial class DotRushServer(CSharpPreferences preferences, ToolInstaller installer) : LanguageServerDefinition
{
    /// <inheritdoc />
    public override string Id => "dotrush";
    /// <inheritdoc />
    public override string DisplayName => "C#";
    /// <inheritdoc />
    public override IReadOnlyList<string> LanguageIds => ["csharp"];
    /// <inheritdoc />
    public override IReadOnlyList<string> FileExtensions => [".cs"];

    /// <inheritdoc />
    public override async Task<ProcessLaunch?> ResolveAsync(LanguageServerContext context, CancellationToken cancellation)
    {
        try
        {
            var dotnet = string.IsNullOrWhiteSpace(preferences.DotnetPath) ? "dotnet" : preferences.DotnetPath;
            if (!await HasSdkAsync(dotnet, cancellation))
            {
                context.Logger.LogWarning("C# requires a .NET SDK; configure the dotnet executable in C# settings.");
                return null;
            }
            if (!await HasRuntimeAsync(dotnet, cancellation))
            {
                context.Logger.LogWarning("C# requires a .NET 10 or later runtime in the selected dotnet installation.");
                return null;
            }

            var path = await ResolvePathAsync(preferences.DotRushPath, ToolReleases.DotRush, installer, context.Logger, cancellation);
            return new ProcessLaunch(dotnet, [path], context.Workspace.RootPath, null);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            context.Logger.LogWarning("Could not start the C# language server: {Reason}", error.Message);
            return null;
        }
    }

    internal static async Task<string> ResolvePathAsync(string custom, ToolRelease release, ToolInstaller installer,
        ILogger logger, CancellationToken cancellation)
    {
        if (!string.IsNullOrWhiteSpace(custom))
        {
            if (!Path.IsPathFullyQualified(custom) || !File.Exists(custom))
            {
                throw new FileNotFoundException("The configured tool path must name an existing absolute file.", custom);
            }
            return custom;
        }

        logger.LogDebug("Preparing {Tool} {Version}; downloading if needed", release.Name, release.Version);
        return await installer.InstallAsync(release, new Progress<long>(bytes =>
            logger.LogDebug("Downloaded {Bytes} bytes for {Tool}", bytes, release.Name)), cancellation);
    }

    static async Task<bool> HasSdkAsync(string executable, CancellationToken cancellation)
    {
        var output = await DotnetInfoAsync(executable, "--list-sdks", cancellation);
        return output.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Any(line => Version.TryParse(line.Split(' ', '-')[0], out var version) && version.Major >= 10);
    }

    static async Task<bool> HasRuntimeAsync(string executable, CancellationToken cancellation)
    {
        var output = await DotnetInfoAsync(executable, "--list-runtimes", cancellation);
        return HasSupportedRuntime(output);
    }

    internal static bool HasSupportedRuntime(string output) =>
        output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Any(static line =>
            line.StartsWith("Microsoft.NETCore.App ", StringComparison.Ordinal)
            && line.Split(' ', StringSplitOptions.RemoveEmptyEntries) is [_, var release, ..]
            && Version.TryParse(release.Split('-')[0], out var version) && version.Major >= 10);

    static async Task<string> DotnetInfoAsync(string executable, string arguments, CancellationToken cancellation)
    {
        using var process = Process.Start(new ProcessStartInfo(executable, arguments)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        }) ?? throw new InvalidOperationException("Could not run dotnet.");
        try
        {
            var stderr = process.StandardError.ReadToEndAsync(cancellation);
            var output = await process.StandardOutput.ReadToEndAsync(cancellation);
            await process.WaitForExitAsync(cancellation);
            await stderr;
            return process.ExitCode == 0 ? output : "";
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(true);
            }
        }
    }

    /// <inheritdoc />
    public override JsonNode? Configuration(string? section, LanguageServerContext context)
    {
        var files = new JsonArray();
        if (context.Workspace.Properties.TryGetValue(WorkspaceProperties.DotnetSolution, out var solution)
            && Path.IsPathFullyQualified(solution))
        {
            files.Add(JsonValue.Create(solution));
        }

        var roslyn = new JsonObject { ["projectOrSolutionFiles"] = files, ["compilerDiagnosticsScope"] = 0 };
        return section switch
        {
            "dotrush.roslyn" => roslyn,
            "dotrush" => new JsonObject { ["roslyn"] = roslyn },
            null or "" => new JsonObject { ["dotrush"] = new JsonObject { ["roslyn"] = roslyn } },
            _ => null
        };
    }

    /// <inheritdoc />
    public override async Task OnInitializedAsync(ILanguageServerConnection connection, LanguageServerContext context,
        CancellationToken cancellation)
    {
        // The server tells each project of the solution on its own; the user wants one line.
        var projects = 0;
        connection.OnNotification("dotrush/projectLoaded", _ => Interlocked.Increment(ref projects));
        connection.OnNotification("dotrush/loadCompleted", _ => context.Logger.LogInformation(
            "C# is ready, projects loaded: {Count}", Interlocked.Exchange(ref projects, 0)));
        cancellation.ThrowIfCancellationRequested();
        await SendConfigurationAsync(connection, context);
    }

    /// <inheritdoc />
    public override async Task OnWorkspaceChangedAsync(ILanguageServerConnection connection, LanguageServerContext context,
        CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        await SendConfigurationAsync(connection, context);
        var folders = new JsonArray();
        if (context.Workspace.RootPath is { } root && Path.IsPathFullyQualified(root))
        {
            folders.Add(new JsonObject { ["uri"] = new Uri(root).AbsoluteUri, ["name"] = Path.GetFileName(root.TrimEnd(Path.DirectorySeparatorChar)) });
        }
        await connection.NotifyAsync("dotrush/reloadWorkspace", new JsonObject { ["workspaceFolders"] = folders });
    }

    /// <inheritdoc />
    public override Task OnDocumentOpenedAsync(ILanguageServerConnection connection, LanguageServerContext context,
        LanguageServerDocument document, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        // dotRush reads the disk copy on didOpen; a full sync makes the editor's unsaved version authoritative.
        return connection.NotifyAsync("textDocument/didChange", new JsonObject
        {
            ["textDocument"] = new JsonObject { ["uri"] = document.Uri, ["version"] = document.Version },
            ["contentChanges"] = new JsonArray(new JsonObject { ["text"] = document.Text }),
        });
    }

    Task SendConfigurationAsync(ILanguageServerConnection connection, LanguageServerContext context) =>
        connection.NotifyAsync("workspace/didChangeConfiguration", new JsonObject { ["settings"] = Configuration(null, context) });
}
