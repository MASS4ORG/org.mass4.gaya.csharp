namespace Gaya.CSharp;

/// <summary>Registers independent C# language server, debugger and .NET task contributions.</summary>
[Plugin("gaya.csharp", "C#")]
public sealed class CSharpPlugin : IPlugin
{
    CSharpPreferences? preferences;
    IDisposable? server;
    IDisposable? debugger;
    IDisposable? tasks;

    /// <inheritdoc />
    public void Configure(IPluginContext context)
    {
        preferences = new CSharpPreferences();
        context.Settings.Register(preferences);
        context.Services.AddSingleton<ToolDownloadProgress>();
        context.Services.AddSingleton<IWorkspaceKind, DotnetWorkspaceKind>();
        context.Chrome.Register(new ChromeDescriptor("gaya.csharp.tools", ChromeSlot.StatusBar,
            static services => services.GetRequiredService<ToolDownloadProgress>()));
    }

    /// <inheritdoc />
    public void Start(IServiceProvider services)
    {
        var tools = new ToolInstaller(progress: services.GetRequiredService<ToolDownloadProgress>());
        server = services.GetRequiredService<ILanguageServerCatalog>().Register(new DotRushServer(preferences!, tools));
        debugger = services.GetRequiredService<IDebugAdapterCatalog>().Register(new NetCoreDebugger(preferences!, tools));
        tasks = services.GetRequiredService<ITaskCatalog>().Register(new DotnetTaskProvider(preferences!));
    }

    /// <inheritdoc />
    public void Stop(IServiceProvider services)
    {
        server?.Dispose();
        debugger?.Dispose();
        tasks?.Dispose();
    }
}

/// <summary>Custom paths for the C# tooling; empty paths use the managed cache and PATH.</summary>
[EditorSetting("C#", Id = "gaya.csharp")]
public sealed class CSharpPreferences
{
    /// <summary>Optional path to the dotnet executable.</summary>
    [EditorSetting("dotnet executable")]
    public string DotnetPath { get; set; } = "";

    /// <summary>Optional path to DotRush.dll; bypasses managed acquisition.</summary>
    [EditorSetting("Language server DLL")]
    public string DotRushPath { get; set; } = "";

    /// <summary>Optional path to a netcoredbg executable; bypasses managed acquisition.</summary>
    [EditorSetting("Debugger executable")]
    public string DebuggerPath { get; set; } = "";
}
