using System.Text.Json;
using System.Text.Json.Nodes;
using Gaya.Sdk;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Gaya.CSharp.Tests;

/// <summary>The solution-wide analysis drives a dedicated server from loading to the last publish.</summary>
public sealed class AnalysisTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("gaya-csharp-analysis-").FullName;
    readonly string source;
    readonly LanguageServerContext context;
    readonly Connection connection = new();
    readonly DotRushServer server = Server();

    /// <summary>Creates a one-project solution on disk.</summary>
    public AnalysisTests()
    {
        source = Path.Combine(root, "Program.cs");
        File.WriteAllText(source, "class Program;");
        File.WriteAllText(Path.Combine(root, "App.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\" />");
        File.WriteAllText(Path.Combine(root, "App.slnx"), "<Solution><Project Path=\"App.csproj\" /></Solution>");
        context = new LanguageServerContext(new Workspace(root, Path.Combine(root, "App.slnx")), NullLogger.Instance);
        connection.Symbols = new JsonArray(new JsonObject
        {
            ["location"] = new JsonObject { ["uri"] = new Uri(source).AbsoluteUri },
        });
    }

    /// <summary>Deletes the solution.</summary>
    public void Dispose() => Directory.Delete(root, true);

    static DotRushServer Server() => new(new CSharpPreferences(), new ToolInstaller())
    {
        AnalysisQuietTime = TimeSpan.FromMilliseconds(50),
    };

    static CancellationToken Token => TestContext.Current.CancellationToken;

    JsonNode Settings => connection.Sent("workspace/didChangeConfiguration")["settings"]!["dotrush"]!["roslyn"]!;

    /// <summary>The user gets one message for a loaded solution, whatever its number of projects.</summary>
    [Fact]
    public async Task ALoadedSolutionIsToldOnce()
    {
        var log = new Messages();
        await server.OnInitializedAsync(connection, new LanguageServerContext(context.Workspace, log), Token);
        for (var load = 0; load < 2; load++)
        {
            connection.Raise("dotrush/projectLoaded", "{}");
            connection.Raise("dotrush/projectLoaded", "{}");
            connection.Raise("dotrush/loadCompleted", "{}");
        }

        Assert.Equal(["C# is ready, projects loaded: 2", "C# is ready, projects loaded: 2"], log.Lines);
    }

    /// <summary>Only a published solution or project that exists can be analyzed.</summary>
    [Fact]
    public void AnalysisNeedsAPublishedTarget()
    {
        Assert.True(server.CanAnalyzeWorkspace(context));
        Assert.False(server.CanAnalyzeWorkspace(
            new LanguageServerContext(new Workspace(root, null), NullLogger.Instance)));
    }

    /// <summary>The solution scopes are sent, a source of the solution is changed once it loaded, and the analysis
    /// ends after the marker and a quiet time.</summary>
    [Fact]
    public async Task CompletesAfterTheMarkerAndAQuietTime()
    {
        var run = server.AnalyzeWorkspaceAsync(connection, context, Token);
        Assert.Equal(2, Settings["compilerDiagnosticsScope"]!.GetValue<int>());
        Assert.Equal(2, Settings["analyzerDiagnosticsScope"]!.GetValue<int>());
        Assert.False(Settings["compileProjectsAfterLoading"]!.GetValue<bool>());
        Assert.True(Settings["restoreProjectsBeforeLoading"]!.GetValue<bool>());
        Assert.DoesNotContain(connection.Messages, message => message.Method == "textDocument/didChange");

        connection.Raise("dotrush/loadCompleted", "{}");
        await connection.Changed.WaitAsync(Token);
        var change = connection.Sent("textDocument/didChange");
        Assert.Equal(new Uri(source).AbsoluteUri, change["textDocument"]!["uri"]!.GetValue<string>());
        Assert.EndsWith($"#error {DotRushServer.Marker}\n",
            change["contentChanges"]![0]!["text"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Equal("class Program;", await File.ReadAllTextAsync(source, Token));

        connection.Raise("textDocument/publishDiagnostics", "{\"diagnostics\":[]}");
        await Task.Delay(150, Token);
        Assert.False(run.IsCompleted);
        connection.Raise("textDocument/publishDiagnostics", $"{{\"message\":\"#error: '{DotRushServer.Marker}'\"}}");
        await run.WaitAsync(TimeSpan.FromSeconds(10), Token);
    }

    /// <summary>A restored solution is not restored again, and cancelling ends the wait for it.</summary>
    [Fact]
    public async Task CancelsWithoutRestoringARestoredSolution()
    {
        Directory.CreateDirectory(Path.Combine(root, "obj"));
        await File.WriteAllTextAsync(Path.Combine(root, "obj", "project.assets.json"), "{}", Token);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var run = server.AnalyzeWorkspaceAsync(connection, context, cancel.Token);

        Assert.False(Settings["restoreProjectsBeforeLoading"]!.GetValue<bool>());
        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
    }

    /// <summary>A load that never ends and a solution without sources fail with a readable message.</summary>
    [Fact]
    public async Task FailsReadably()
    {
        var slow = new DotRushServer(new CSharpPreferences(), new ToolInstaller())
        {
            LoadLimit = TimeSpan.FromMilliseconds(20),
        };
        await Assert.ThrowsAsync<TimeoutException>(() => slow.AnalyzeWorkspaceAsync(connection, context, Token));

        connection.Symbols = new JsonArray();
        var run = server.AnalyzeWorkspaceAsync(connection, context, Token);
        connection.Raise("dotrush/loadCompleted", "{}");
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => run);
        Assert.Contains("App.slnx", error.Message, StringComparison.Ordinal);
    }

    /// <summary>The marker and generated files under an obj folder are not reported.</summary>
    [Fact]
    public async Task HidesTheMarkerAndIntermediateFiles()
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var run = server.AnalyzeWorkspaceAsync(connection, context, cancel.Token);
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);

        Assert.True(server.ReportsDiagnostic(source, "CS0219", "unused"));
        Assert.False(server.ReportsDiagnostic(source, "CS1029", $"#error: '{DotRushServer.Marker}'"));
        Assert.False(server.ReportsDiagnostic(Path.Combine(root, "obj", "Debug", "A.cs"), "CS1", "x"));
        Assert.True(server.ReportsDiagnostic(Path.Combine(root, "obj.cs"), "CS1", "x"));
    }

    sealed class Workspace(string root, string? solution) : IWorkspaceContext
    {
        public string? RootPath => root;

        public IReadOnlyDictionary<string, string> Properties { get; } = solution is null
            ? new Dictionary<string, string>()
            : new Dictionary<string, string> { [WorkspaceProperties.DotnetSolution] = solution };

        public event Action? Changed { add { } remove { } }
    }

    sealed class Messages : ILogger
    {
        public List<string> Lines { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Lines.Add(formatter(state, exception));
    }

    sealed class Connection : ILanguageServerConnection
    {
        readonly Dictionary<string, Action<JsonElement?>> handlers = [];
        readonly TaskCompletionSource changed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public List<(string Method, JsonNode? Value)> Messages { get; } = [];

        public JsonNode Symbols { get; set; } = new JsonArray();

        public Task Changed => changed.Task;

        public JsonNode Sent(string method) => Messages.Last(message => message.Method == method).Value!;

        public void Raise(string method, string json)
        {
            using var document = JsonDocument.Parse(json);
            handlers[method](document.RootElement.Clone());
        }

        public Task NotifyAsync(string method, JsonNode? parameters)
        {
            Messages.Add((method, parameters));
            if (method == "textDocument/didChange")
            {
                changed.TrySetResult();
            }
            return Task.CompletedTask;
        }

        public IDisposable OnNotification(string method, Action<JsonElement?> handler)
        {
            handlers[method] = handler;
            return new Subscription();
        }

        public Task<JsonElement?> RequestAsync(
            string method, JsonNode? parameters, CancellationToken cancellation) =>
            Task.FromResult<JsonElement?>(JsonSerializer.SerializeToElement(Symbols));

        sealed class Subscription : IDisposable
        {
            public void Dispose()
            {
            }
        }
    }
}
