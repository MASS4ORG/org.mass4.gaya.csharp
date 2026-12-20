using System.Runtime.InteropServices;

namespace Gaya.CSharp;

internal sealed record ToolRelease(string Name, string Version, string Url, string Sha256, string Executable, bool Tar)
{
    /// <summary>What the user sees while it is downloaded.</summary>
    public string Title { get; init; } = Name;
}

internal static class ToolReleases
{
    static readonly Dictionary<(OSPlatform Platform, Architecture Architecture), (string Name, string Sha256)> Debuggers = new()
    {
        [(OSPlatform.Windows, Architecture.X64)] = ("win64.zip",
            "3c410a45fa502415203a94fcb88654af65bf8e3dac158a5527a722e7a6b9274a"),
        [(OSPlatform.Linux, Architecture.X64)] = ("linux-amd64.tar.gz",
            "080eb3b2d2152465f599d3b33d1ee6e747794e11cc0a3773ec689f5e5f2c5afa"),
        [(OSPlatform.Linux, Architecture.Arm64)] = ("linux-arm64.tar.gz",
            "065ff49badec8a695dbea2de6ab6a330c774a191e426a217ab8cc05250627ccb"),
        [(OSPlatform.OSX, Architecture.Arm64)] = ("osx-arm64.zip",
            "f4fa33b3ff874910cc184b4bb3b9c56d0abdf5c6521cee0b144d7c6e4a6e59ea"),
    };

    internal static readonly ToolRelease DotRush = new("dotrush", "2026.11",
        "https://github.com/JaneySprings/DotRush/releases/download/2026.11/DotRush.Bundle.LanguageServer.zip",
        "6270b3b0434721e02be03ec13863e7e202b32bd513601bd00e0982957f5edf59", "DotRush.dll", false)
    {
        Title = "C# language server",
    };

    internal static ToolRelease? Debugger()
    {
        var platform = OperatingSystem.IsWindows() ? OSPlatform.Windows :
            OperatingSystem.IsLinux() ? OSPlatform.Linux : OperatingSystem.IsMacOS() ? OSPlatform.OSX : default;
        return Debugger(platform, RuntimeInformation.ProcessArchitecture);
    }

    internal static ToolRelease? Debugger(OSPlatform platform, Architecture arch)
    {
        if (!Debuggers.TryGetValue((platform, arch), out var asset))
        {
            return null;
        }

        return new("netcoredbg", "3.2.0-1092",
            $"https://github.com/Samsung/netcoredbg/releases/download/3.2.0-1092/netcoredbg-{asset.Name}", asset.Sha256,
            platform == OSPlatform.Windows ? "netcoredbg.exe" : "netcoredbg",
            asset.Name.EndsWith(".gz", StringComparison.Ordinal))
        {
            Title = "C# debugger",
        };
    }
}
