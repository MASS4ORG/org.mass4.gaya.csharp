using Gaya.Sdk;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Gaya.CSharp.Tests;

/// <summary>The .NET debugger offers a launch per application that builds the project first and starts what it built.</summary>
public sealed class DebugConfigurationTests : IDisposable
{
    readonly string root = Path.Combine(Path.GetTempPath(), $"gaya-dotnet-debug-{Guid.NewGuid():N}");
    readonly Workspace workspace = new();

    public DebugConfigurationTests()
    {
        Directory.CreateDirectory(root);
        workspace.RootPath = root;
    }

    public void Dispose() => Directory.Delete(root, true);

    string Write(string relative, string text)
    {
        var path = Path.GetFullPath(Path.Combine(root, relative));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    static NetCoreDebugger Debugger(CSharpPreferences? preferences = null) =>
        new(preferences ?? new CSharpPreferences(), new ToolInstaller());

    Task<IReadOnlyList<DebugConfigurationTemplate>> Configurations(NetCoreDebugger debugger) =>
        debugger.GetConfigurationsAsync(new DebugAdapterContext(workspace, NullLogger.Instance),
            TestContext.Current.CancellationToken);

    /// <summary>MSBuild prints its properties as JSON, possibly after other output.</summary>
    [Fact]
    public void ThePropertiesAreReadFromMsbuildOutput()
    {
        var (path, frameworks) = DotnetTargets.Parse("""
            warning text
            {
              "Properties": {
                "TargetPath": "C:\\a\\b.dll",
                "TargetFrameworks": "net10.0;net11.0"
              }
            }
            """);

        Assert.Equal(@"C:\a\b.dll", path);
        Assert.Equal("net10.0;net11.0", frameworks);
    }

    /// <summary>Output that is not the expected JSON says nothing.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("MSBUILD : error MSB1009")]
    [InlineData("{ \"Properties\": 3 }")]
    [InlineData("{ broken")]
    public void UnexpectedOutputHasNoProperties(string output) => Assert.Equal((null, null), DotnetTargets.Parse(output));

    /// <summary>A folder that is no .NET workspace, and a missing folder, offer no configuration.</summary>
    [Fact]
    public async Task OtherFoldersOfferNothing()
    {
        Write("notes.md", "text");
        Assert.Empty(await Configurations(Debugger()));

        workspace.RootPath = Path.Combine(root, "missing");
        Assert.Empty(await Configurations(Debugger()));
    }

    /// <summary>A project MSBuild cannot evaluate is left out instead of failing the lookup.</summary>
    [Fact]
    public async Task AProjectThatCannotBeEvaluatedIsSkipped()
    {
        Write("App/App.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><OutputType>Exe</OutputType></PropertyGroup></Project>");
        Write("App.slnx", "<Solution><Project Path=\"App/App.csproj\" /></Solution>");
        var preferences = new CSharpPreferences { DotnetPath = Path.Combine(root, "no-such-dotnet") };

        Assert.Empty(await Configurations(Debugger(preferences)));
    }

    /// <summary>Each application becomes a launch of its built assembly, run in its folder after its own build task.</summary>
    [Fact]
    public async Task EachApplicationGetsALaunchThatBuildsFirst()
    {
        Assert.SkipUnless(DotnetAvailable(), "No dotnet SDK on this machine.");
        Write("Lib/Lib.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>");
        var app = Write("Cli/Cli.csproj",
            "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><OutputType>Exe</OutputType><TargetFrameworks>net9.0;net10.0</TargetFrameworks></PropertyGroup></Project>");
        Write("App.slnx", "<Solution><Project Path=\"Lib/Lib.csproj\" /><Project Path=\"Cli/Cli.csproj\" /></Solution>");
        var debugger = Debugger();

        var configurations = await Configurations(debugger);

        var launch = Assert.Single(configurations);
        Assert.Equal(("Cli", "launch"), (launch.Name, launch.Request));
        var configuration = launch.Configuration;
        Assert.Equal("coreclr", (string?)configuration["type"]);
        Assert.Equal(Path.GetDirectoryName(app), (string?)configuration["cwd"]);
        Assert.Equal($"dotnet.build:{Path.Combine("Cli", "Cli.csproj")}", (string?)configuration["preLaunchTask"]);
        var program = (string?)configuration["program"];
        Assert.EndsWith(Path.Combine("net10.0", "Cli.dll"), program, StringComparison.OrdinalIgnoreCase);
    }

    static bool DotnetAvailable()
    {
        try
        {
            using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("dotnet", "--version")
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            });
            process?.WaitForExit(30_000);
            return process?.ExitCode == 0;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    sealed class Workspace : IWorkspaceContext
    {
        public string? RootPath { get; set; }
        public IReadOnlyDictionary<string, string> Properties { get; set; } = new Dictionary<string, string>();
        public event Action? Changed { add { } remove { } }
    }
}
