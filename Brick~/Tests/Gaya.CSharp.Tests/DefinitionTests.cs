using System.Text.Json;
using System.Text.Json.Nodes;
using Gaya.Sdk;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Gaya.CSharp.Tests;

/// <summary>C# definitions configure servers and adapters through the shared SDK contracts.</summary>
public sealed class DefinitionTests
{
    /// <summary>The pinned server rolls forward to a compatible runtime in the selected dotnet installation.</summary>
    [Theory]
    [InlineData("Microsoft.NETCore.App 10.0.1 [runtime]", true)]
    [InlineData("Microsoft.NETCore.App 11.0.1 [runtime]", true)]
    [InlineData("Microsoft.NETCore.App 9.0.9 [runtime]", false)]
    [InlineData("Microsoft.AspNetCore.App 11.0.1 [runtime]", false)]
    [InlineData("", false)]
    public void ServerRuntimeMatchesItsRollForwardPolicy(string runtimes, bool available) =>
        Assert.Equal(available, DotRushServer.HasSupportedRuntime(runtimes));

    /// <summary>Opening a dirty document synchronizes its unsaved buffer after dotRush reads the disk copy.</summary>
    [Fact]
    public async Task OpeningSynchronizesTheUnsavedDocumentVersion()
    {
        var connection = new Connection();
        var server = new DotRushServer(new CSharpPreferences(), new ToolInstaller());
        await server.OnDocumentOpenedAsync(connection, new LanguageServerContext(new Workspace(), NullLogger.Instance),
            new LanguageServerDocument("file:///sample.cs", "csharp", 17, "unsaved buffer"),
            TestContext.Current.CancellationToken);
        var message = Assert.Single(connection.Messages);
        Assert.Equal("textDocument/didChange", message.Method);
        Assert.Equal("file:///sample.cs", message.Value!["textDocument"]!["uri"]!.GetValue<string>());
        Assert.Equal(17, message.Value["textDocument"]!["version"]!.GetValue<int>());
        Assert.Equal("unsaved buffer", message.Value["contentChanges"]![0]!["text"]!.GetValue<string>());
    }
    /// <summary>dotRush receives its solution and diagnostics settings before workspace loading and reload.</summary>
    [Fact]
    public async Task ServerConfiguresAndReloadsWorkspace()
    {
        var workspace = new Workspace();
        var server = new DotRushServer(new CSharpPreferences(), new ToolInstaller());
        var context = new LanguageServerContext(workspace, NullLogger.Instance);
        var connection = new Connection();
        await server.OnInitializedAsync(connection, context, CancellationToken.None);
        Assert.Equal("workspace/didChangeConfiguration", connection.Messages[0].Method);
        Assert.Equal(workspace.Properties[WorkspaceProperties.DotnetSolution],
            connection.Messages[0].Value!["settings"]!["dotrush"]!["roslyn"]!["projectOrSolutionFiles"]![0]!.GetValue<string>());
        Assert.Equal(0, server.Configuration("dotrush.roslyn", context)!["compilerDiagnosticsScope"]!.GetValue<int>());
        await server.OnWorkspaceChangedAsync(connection, context, CancellationToken.None);
        Assert.Equal("workspace/didChangeConfiguration", connection.Messages[1].Method);
        Assert.Equal("dotrush/reloadWorkspace", connection.Messages[2].Method);
        Assert.Single(connection.Messages[2].Value!["workspaceFolders"]!.AsArray());
        Assert.Equal(["csharp"], server.LanguageIds);
        Assert.Equal([".cs"], server.FileExtensions);
        Assert.NotNull(server.Configuration("dotrush", context)!["roslyn"]);
        Assert.Null(server.Configuration("unknown", context));
    }

    /// <summary>A folder without a selected solution sends no project paths or stale workspace folders.</summary>
    [Fact]
    public async Task ServerConfiguresAnEmptyWorkspace()
    {
        var server = new DotRushServer(new CSharpPreferences(), new ToolInstaller());
        var context = new LanguageServerContext(new EmptyWorkspace(), NullLogger.Instance);
        var settings = server.Configuration(null, context)!;
        Assert.Empty(settings["dotrush"]!["roslyn"]!["projectOrSolutionFiles"]!.AsArray());
        Assert.Equal(settings.ToJsonString(), server.Configuration("", context)!.ToJsonString());
        var connection = new Connection();
        await server.OnWorkspaceChangedAsync(connection, context, TestContext.Current.CancellationToken);
        Assert.Empty(connection.Messages[^1].Value!["workspaceFolders"]!.AsArray());
    }

    /// <summary>The installed SDK resolves a custom server without downloading it.</summary>
    [Fact]
    public async Task ServerUsesCustomToolWithInstalledSdk()
    {
        var path = Path.GetTempFileName();
        try
        {
            var server = new DotRushServer(new CSharpPreferences { DotRushPath = path }, new ToolInstaller());
            var launch = await server.ResolveAsync(new LanguageServerContext(new Workspace(), NullLogger.Instance),
                TestContext.Current.CancellationToken);
            Assert.NotNull(launch);
            Assert.Equal("dotnet", launch.FileName);
            Assert.Equal([path], launch.Arguments);
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>A missing dotnet executable is reported as unavailable.</summary>
    [Fact]
    public async Task ServerRejectsMissingDotnet()
    {
        var server = new DotRushServer(new CSharpPreferences { DotnetPath = Path.Combine(Path.GetTempPath(),
            Guid.NewGuid().ToString("N")) }, new ToolInstaller());
        Assert.Null(await server.ResolveAsync(new LanguageServerContext(new Workspace(), NullLogger.Instance),
            TestContext.Current.CancellationToken));
    }

    /// <summary>A custom adapter path avoids downloads and retains launch and attach templates.</summary>
    [Fact]
    public async Task DebuggerUsesCustomPathAndOffersTemplates()
    {
        var path = Path.GetTempFileName();
        var debugger = new NetCoreDebugger(new CSharpPreferences { DebuggerPath = path }, new ToolInstaller());
        try
        {
            var launch = await debugger.ResolveAsync(new DebugAdapterContext(new Workspace(), NullLogger.Instance), CancellationToken.None);
            Assert.NotNull(launch);
            Assert.Equal(["--interpreter=vscode"], launch.Arguments);
            Assert.Equal(["launch", "attach"], debugger.Templates.Select(t => t.Request));
            Assert.Equal("coreclr", debugger.Id);
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>A bad explicit path is reported instead of silently acquiring a different debugger.</summary>
    [Fact]
    public async Task InvalidCustomPathDoesNotFallBackToDownloading()
    {
        var debugger = new NetCoreDebugger(new CSharpPreferences { DebuggerPath = "relative-debugger" }, new ToolInstaller());
        Assert.Null(await debugger.ResolveAsync(new DebugAdapterContext(new Workspace(), NullLogger.Instance), CancellationToken.None));
    }

    /// <summary>The language brick remains independent of the editor brick and engine.</summary>
    [Fact]
    public void BrickDoesNotReferenceAnotherBrickOrHost()
    {
        var names = typeof(CSharpPlugin).Assembly.GetReferencedAssemblies().Select(assembly => assembly.Name ?? "");
        Assert.DoesNotContain(names, name => name.StartsWith("Turian", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("Gaya.TextEditor", StringComparison.OrdinalIgnoreCase));
    }

    sealed class EmptyWorkspace : IWorkspaceContext
    {
        public string? RootPath => null;
        public IReadOnlyDictionary<string, string> Properties { get; } = new Dictionary<string, string>();
        public event Action? Changed { add { } remove { } }
    }

    sealed class Workspace : IWorkspaceContext
    {
        public string? RootPath => Path.GetTempPath();
        public IReadOnlyDictionary<string, string> Properties { get; } = new Dictionary<string, string>
        {
            [WorkspaceProperties.DotnetSolution] = Path.Combine(Path.GetTempPath(), "project.slnx")
        };
        public event Action? Changed { add { } remove { } }
    }

    sealed class Connection : ILanguageServerConnection
    {
        public List<(string Method, JsonNode? Value)> Messages { get; } = [];
        public Task NotifyAsync(string method, JsonNode? parameters)
        {
            Messages.Add((method, parameters));
            return Task.CompletedTask;
        }
        public IDisposable OnNotification(string method, Action<JsonElement?> handler) => new Subscription();
        public Task<JsonElement?> RequestAsync(string method, JsonNode? parameters, CancellationToken cancellation) => Task.FromResult<JsonElement?>(null);
        sealed class Subscription : IDisposable { public void Dispose() { } }
    }
}
