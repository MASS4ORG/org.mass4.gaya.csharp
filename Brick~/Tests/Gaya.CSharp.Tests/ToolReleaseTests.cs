using System.Runtime.InteropServices;
using Gaya.CSharp;
using Xunit;

namespace Gaya.CSharp.Tests;

/// <summary>Debugger releases map supported platforms to pinned assets.</summary>
public sealed class ToolReleaseTests
{
    /// <summary>Each supported platform selects its matching archive and pinned digest.</summary>
    [Theory]
    [InlineData("WINDOWS", Architecture.X64, "win64.zip", "3c410a45fa502415203a94fcb88654af65bf8e3dac158a5527a722e7a6b9274a", "netcoredbg.exe", false)]
    [InlineData("LINUX", Architecture.X64, "linux-amd64.tar.gz", "080eb3b2d2152465f599d3b33d1ee6e747794e11cc0a3773ec689f5e5f2c5afa", "netcoredbg", true)]
    [InlineData("LINUX", Architecture.Arm64, "linux-arm64.tar.gz", "065ff49badec8a695dbea2de6ab6a330c774a191e426a217ab8cc05250627ccb", "netcoredbg", true)]
    [InlineData("OSX", Architecture.Arm64, "osx-arm64.zip", "f4fa33b3ff874910cc184b4bb3b9c56d0abdf5c6521cee0b144d7c6e4a6e59ea", "netcoredbg", false)]
    public void SelectsPinnedDebugger(string platform, Architecture arch, string asset, string digest, string executable, bool tar)
    {
        var release = Assert.IsType<ToolRelease>(ToolReleases.Debugger(OSPlatform.Create(platform), arch));
        Assert.Equal("netcoredbg", release.Name);
        Assert.Equal("3.2.0-1092", release.Version);
        Assert.Equal($"https://github.com/Samsung/netcoredbg/releases/download/3.2.0-1092/netcoredbg-{asset}", release.Url);
        Assert.Equal(digest, release.Sha256);
        Assert.Equal(executable, release.Executable);
        Assert.Equal(tar, release.Tar);
    }

    /// <summary>Unsupported operating systems and architectures have no debugger release.</summary>
    [Theory]
    [InlineData("WINDOWS", Architecture.Arm64)]
    [InlineData("WINDOWS", Architecture.X86)]
    [InlineData("LINUX", Architecture.X86)]
    [InlineData("OSX", Architecture.X64)]
    [InlineData("FREEBSD", Architecture.X64)]
    public void RejectsUnsupportedDebugger(string platform, Architecture arch) =>
        Assert.Null(ToolReleases.Debugger(OSPlatform.Create(platform), arch));
}
