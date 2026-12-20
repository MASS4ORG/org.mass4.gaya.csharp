using System.Diagnostics;

namespace Gaya.CSharp;

/// <summary>The solution-wide analysis, which runs on a dotRush started for it alone: an editing session analyzes only
/// the open document.</summary>
internal sealed partial class DotRushServer
{
    // An error added in memory to one source file: its arrival is the only sign that the analysis published. No project
    // setting and no pragma can turn an #error off, unlike a #warning.
    internal const string Marker = "gayaSolutionAnalysisEnd";
    const int SolutionScope = 2;

    // One of them is in the name of nearly every symbol.
    static readonly string[] SymbolQueries = ["a", "e", "i", "o", "u"];

    string? analyzedRoot;

    /// <summary>How long the published diagnostics must rest before the analysis counts as finished.</summary>
    internal TimeSpan AnalysisQuietTime { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>How long restoring and loading the solution may take.</summary>
    internal TimeSpan LoadLimit { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>How long the analysis of a loaded solution may take.</summary>
    internal TimeSpan AnalysisLimit { get; init; } = TimeSpan.FromMinutes(15);

    /// <inheritdoc />
    public override bool CanAnalyzeWorkspace(LanguageServerContext context) => Target(context) is not null;

    /// <inheritdoc />
    public override bool ReportsDiagnostic(string path, string code, string message) =>
        !message.Contains(Marker, StringComparison.Ordinal) && !IsIntermediate(path, analyzedRoot);

    /// <inheritdoc />
    public override async Task AnalyzeWorkspaceAsync(ILanguageServerConnection connection,
        LanguageServerContext context, CancellationToken cancellation)
    {
        var target = Target(context)
            ?? throw new InvalidOperationException("The folder has no .NET solution or project to analyze.");
        analyzedRoot = context.Workspace.RootPath;
        await LoadSolutionAsync(connection, target, cancellation);
        await WithinAsync(AnalysisLimit, "The C# analysis did not finish in time.",
            token => PublishSolutionAsync(connection, target, token), cancellation);
    }

    static string? Target(LanguageServerContext context) =>
        context.Workspace.Properties.TryGetValue(WorkspaceProperties.DotnetSolution, out var target)
        && Path.IsPathFullyQualified(target) && File.Exists(target) ? target : null;

    static bool IsIntermediate(string path, string? root) =>
        (root is null ? path : Path.GetRelativePath(root, path))
        .Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).SkipLast(1).Contains("obj");

    async Task LoadSolutionAsync(ILanguageServerConnection connection, string target, CancellationToken cancellation)
    {
        var loaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var subscription = connection.OnNotification("dotrush/loadCompleted", _ => loaded.TrySetResult());
        var restore = DotnetProjects.Listed(target).Any(static project =>
            !File.Exists(Path.Combine(Path.GetDirectoryName(project)!, "obj", "project.assets.json")));
        await connection.NotifyAsync("workspace/didChangeConfiguration", new JsonObject
        {
            ["settings"] = new JsonObject
            {
                ["dotrush"] = new JsonObject
                {
                    ["roslyn"] = new JsonObject
                    {
                        ["projectOrSolutionFiles"] = new JsonArray(JsonValue.Create(target)),
                        ["compilerDiagnosticsScope"] = SolutionScope,
                        ["analyzerDiagnosticsScope"] = SolutionScope,
                        ["restoreProjectsBeforeLoading"] = restore,
                        ["compileProjectsAfterLoading"] = false,
                    },
                },
            },
        });
        await WithinAsync(LoadLimit, "The solution did not load in time.",
            token => loaded.Task.WaitAsync(token), cancellation);
    }

    async Task PublishSolutionAsync(ILanguageServerConnection connection, string target, CancellationToken cancellation)
    {
        var source = await FindSourceAsync(connection, cancellation)
            ?? throw new InvalidOperationException(
                $"{Path.GetFileName(target)} has no C# source that could be loaded; see the log.");
        var marked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var lastPublish = 0L;
        using var subscription = connection.OnNotification("textDocument/publishDiagnostics", parameters =>
        {
            Volatile.Write(ref lastPublish, Stopwatch.GetTimestamp());
            if (parameters is { } wave && wave.GetRawText().Contains(Marker, StringComparison.Ordinal))
            {
                marked.TrySetResult();
            }
        });
        var text = await File.ReadAllTextAsync(source, cancellation);
        await connection.NotifyAsync("textDocument/didChange", new JsonObject
        {
            ["textDocument"] = new JsonObject { ["uri"] = new Uri(source).AbsoluteUri, ["version"] = 1 },
            ["contentChanges"] = new JsonArray(new JsonObject { ["text"] = $"{text}\n#error {Marker}\n" }),
        });
        await marked.Task.WaitAsync(cancellation);
        TimeSpan idle;
        while ((idle = Stopwatch.GetElapsedTime(Volatile.Read(ref lastPublish))) < AnalysisQuietTime)
        {
            await Task.Delay(AnalysisQuietTime - idle, cancellation);
        }
    }

    // dotRush analyzes nothing for a file outside the solution, so the file comes from the symbols it loaded.
    async Task<string?> FindSourceAsync(ILanguageServerConnection connection, CancellationToken cancellation)
    {
        foreach (var query in SymbolQueries)
        {
            var symbols = await connection.RequestAsync(
                "workspace/symbol", new JsonObject { ["query"] = query }, cancellation);
            if (symbols is not { ValueKind: JsonValueKind.Array } list)
            {
                continue;
            }

            foreach (var symbol in list.EnumerateArray())
            {
                var uri = symbol.GetProperty("location").GetProperty("uri").GetString();
                if (Uri.TryCreate(uri, UriKind.Absolute, out var parsed) && parsed.IsFile
                    && CanCarryMarker(parsed.LocalPath))
                {
                    return parsed.LocalPath;
                }
            }
        }

        return null;
    }

    // Generated files are left alone.
    bool CanCarryMarker(string path) =>
        path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
        && !path.EndsWith(".g.cs", StringComparison.OrdinalIgnoreCase)
        && File.Exists(path) && !IsIntermediate(path, analyzedRoot);

    static async Task WithinAsync(TimeSpan limit, string failure, Func<CancellationToken, Task> work,
        CancellationToken cancellation)
    {
        using var bounded = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        bounded.CancelAfter(limit);
        try
        {
            await work(bounded.Token);
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            throw new TimeoutException(failure);
        }
    }
}
