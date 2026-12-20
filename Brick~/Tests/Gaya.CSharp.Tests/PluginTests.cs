using System.Globalization;
using System.Numerics;
using Gaya.Sdk;
using Guinevere;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using SkiaSharp;
using Xunit;

namespace Gaya.CSharp.Tests;

/// <summary>Exercises the C# plugin's registrations and download status rendering.</summary>
public sealed class PluginTests
{
    /// <summary>Configure and start contribute C# tooling; stop releases both registrations.</summary>
    [Fact]
    public void LifecycleRegistersAndRemovesContributions()
    {
        var context = new Context();
        var servers = new Servers();
        var adapters = new Adapters();
        var tasks = new Tasks();
        context.Services.AddSingleton<ILanguageServerCatalog>(servers);
        context.Services.AddSingleton<IDebugAdapterCatalog>(adapters);
        var plugin = new CSharpPlugin();
        plugin.Stop(null!);
        plugin.Configure(context);
        Assert.IsType<CSharpPreferences>(Assert.Single(context.SettingsRegistry.Items));
        var chrome = Assert.Single(context.ChromeRegistry.Items);
        Assert.Equal("gaya.csharp.tools", chrome.Id);
        Assert.Equal(ChromeSlot.StatusBar, chrome.Slot);
        Assert.Contains(context.Services, static descriptor => descriptor.ServiceType == typeof(ToolDownloadProgress)
            && descriptor.Lifetime == ServiceLifetime.Singleton);
        Assert.Contains(context.Services, static descriptor => descriptor.ServiceType == typeof(IWorkspaceKind)
            && descriptor.ImplementationType == typeof(DotnetWorkspaceKind) && descriptor.Lifetime == ServiceLifetime.Singleton);
        var services = new Services(servers, adapters, tasks);
        var progress = services.GetRequiredService<ToolDownloadProgress>();
        Assert.Same(progress, services.GetRequiredService<ToolDownloadProgress>());
        Assert.Same(progress, chrome.Factory(services));

        plugin.Start(services);
        var server = Assert.Single(servers.All);
        Assert.Equal("dotrush", server.Id);
        Assert.Equal("C#", server.DisplayName);
        Assert.Equal(["csharp"], server.LanguageIds);
        Assert.Equal([".cs"], server.FileExtensions);
        var adapter = Assert.Single(adapters.All);
        Assert.Equal("coreclr", adapter.Id);
        Assert.Equal("C# debugger", adapter.DisplayName);
        Assert.Equal(["csharp"], adapter.LanguageIds);
        Assert.Equal("gaya.csharp.dotnet", Assert.Single(tasks.All).Id);
        plugin.Stop(services);
        Assert.Empty(servers.All);
        Assert.Empty(adapters.All);
        Assert.Empty(tasks.All);
    }

    /// <summary>Progress renders percentages, unknown sizes and concurrent downloads until completed.</summary>
    [Fact]
    public void ProgressRendersAndCompletesDownloads()
    {
        var progress = new ToolDownloadProgress();
        AssertRendered(progress, "");
        progress.Report("server", 25, 100);
        AssertRendered(progress, "server: 25%");
        progress.Report("server", 200, 100);
        AssertRendered(progress, "server: 100%");
        progress.Report("debugger", 1572864, null);
        var size = (1.5).ToString("F1", CultureInfo.CurrentCulture);
        AssertRendered(progress, $"server: 100% · debugger: {size} MB");
        progress.Report("debugger", 1572864, 0);
        AssertRendered(progress, $"server: 100% · debugger: {size} MB");
        progress.Complete("server");
        progress.Complete("missing");
        AssertRendered(progress, $"debugger: {size} MB");
        progress.Complete("debugger");
        AssertRendered(progress, "");
    }

    static void AssertRendered(ToolDownloadProgress progress, string expected) =>
        Assert.Equal(Render(progress.Render), Render(gui =>
        {
            if (expected.Length > 0)
            {
                var theme = ThemeTokens.Current;
                gui.DrawText(expected, theme.Text(12f), theme.InkDim, centerInRect: false);
            }
        }));

    static byte[] Render(Action<Gui> draw)
    {
        using var surface = SKSurface.Create(new SKImageInfo(600, 80));
        var font = Font.FromFamilyName("sans-serif", 14);
        var gui = new Gui { Input = new Input() };
        surface.Canvas.Clear(SKColors.Transparent);
        gui.SetStage(Pass.Pass1Build);
        gui.BeginFrame(surface.Canvas, font, font);
        draw(gui);
        gui.CalculateLayout();
        gui.SetStage(Pass.Pass2Render);
        draw(gui);
        gui.Render();
        gui.EndFrame();
        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    sealed class Services(Servers servers, Adapters adapters, Tasks tasks) : IServiceProvider
    {
        readonly ToolDownloadProgress progress = new();
        public object? GetService(Type type) => type == typeof(ILanguageServerCatalog) ? servers
            : type == typeof(IDebugAdapterCatalog) ? adapters
            : type == typeof(ITaskCatalog) ? tasks
            : type == typeof(ToolDownloadProgress) ? progress : null;
    }

    sealed class Context : IPluginContext
    {
        public IServiceCollection Services { get; } = new ServiceCollection();
        public Settings SettingsRegistry { get; } = new();
        public Chrome ChromeRegistry { get; } = new();
        public ISettingsRegistry Settings => SettingsRegistry;
        public IChromeRegistry Chrome => ChromeRegistry;
        public IPanelRegistry Panels => throw new NotSupportedException();
        public IDocumentKindRegistry DocumentKinds => throw new NotSupportedException();
        public ICommandRegistry Commands => throw new NotSupportedException();
        public IMenuRegistry Menus => throw new NotSupportedException();
        public IShortcutRegistry Shortcuts => throw new NotSupportedException();
        public IThemeTokenRegistry Themes => throw new NotSupportedException();
        public ILogger Logger => NullLogger.Instance;
        public IReadOnlyList<string> CommandLineArgs => [];
    }

    sealed class Settings : ISettingsRegistry
    {
        public List<object> Items { get; } = [];
        public void Register(object target) => Items.Add(target);
        public void Remove(string pageId) => throw new NotSupportedException();
    }

    sealed class Chrome : IChromeRegistry
    {
        public List<ChromeDescriptor> Items { get; } = [];
        public void Register(ChromeDescriptor descriptor) => Items.Add(descriptor);
        public void Replace(ChromeDescriptor descriptor) => throw new NotSupportedException();
        public void Remove(string chromeId) => throw new NotSupportedException();
    }

    sealed class Servers : ILanguageServerCatalog
    {
        readonly List<LanguageServerDefinition> items = [];
        public IReadOnlyList<LanguageServerDefinition> All => items;
        public event Action? Changed { add { } remove { } }
        public IDisposable Register(LanguageServerDefinition definition)
        {
            items.Add(definition);
            return new Registration(() => items.Remove(definition));
        }
        public LanguageServerDefinition? ForExtension(string extension) => throw new NotSupportedException();
    }

    sealed class Adapters : IDebugAdapterCatalog
    {
        readonly List<DebugAdapterDefinition> items = [];
        public IReadOnlyList<DebugAdapterDefinition> All => items;
        public event Action? Changed { add { } remove { } }
        public IDisposable Register(DebugAdapterDefinition definition)
        {
            items.Add(definition);
            return new Registration(() => items.Remove(definition));
        }
        public DebugAdapterDefinition? ForType(string type) => throw new NotSupportedException();
        public DebugAdapterDefinition? ForLanguage(string languageId) => throw new NotSupportedException();
    }

    sealed class Tasks : ITaskCatalog
    {
        readonly List<ITaskProvider> items = [];
        public IReadOnlyList<ITaskProvider> All => items;
        public event Action? Changed { add { } remove { } }
        public IDisposable Register(ITaskProvider provider)
        {
            items.Add(provider);
            return new Registration(() => items.Remove(provider));
        }
        public Task<IReadOnlyList<WorkspaceTask>> GetTasksAsync(CancellationToken cancellation = default) =>
            throw new NotSupportedException();
        public Task<WorkspaceTask?> GetDefaultAsync(WorkspaceTaskGroup group, CancellationToken cancellation = default) =>
            throw new NotSupportedException();
    }

    sealed class Registration(Action remove) : IDisposable
    {
        public void Dispose() => remove();
    }

    sealed class Input : IInputHandler
    {
        public bool IsAnyKeyDown => false;
        public Vector2 MouseDelta => default;
        public Vector2 MousePosition => new(-1, -1);
        public Vector2 PrevMousePosition => MousePosition;
        public float MouseWheelDelta => 0;
        public bool IsKeyPressed(KeyboardKey key) => false;
        public bool IsKeyDown(KeyboardKey key) => false;
        public bool IsKeyUp(KeyboardKey key) => true;
        public bool IsMouseButtonPressed(MouseButton button) => false;
        public bool IsMouseButtonDown(MouseButton button) => false;
        public bool IsMouseButtonUp(MouseButton button) => true;
        public string GetTypedCharacters() => "";
        public string GetClipboardText() => "";
        public void SetClipboardText(string text) { }
    }
}
