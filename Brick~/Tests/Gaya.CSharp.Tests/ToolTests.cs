using System.IO.Compression;
using System.Formats.Tar;
using System.Net;
using System.Security.Cryptography;
using Gaya.CSharp;
using Xunit;

namespace Gaya.CSharp.Tests;

/// <summary>Tool installation validates archives before atomically publishing a reusable cache entry.</summary>
public sealed class ToolTests
{
    /// <summary>Archive paths cannot escape the staging directory.</summary>
    [Theory]
    [InlineData("../outside")]
    [InlineData("/absolute")]
    [InlineData("folder/../../outside")]
    [InlineData("C:/outside")]
    [InlineData("folder\\outside")]
    public void RejectsUnsafePaths(string name) =>
        Assert.Throws<InvalidDataException>(() => ToolInstaller.SafePath(Path.GetTempPath(), name));

    /// <summary>A verified archive is published once and reused without a second download.</summary>
    [Fact]
    public async Task VerifiesAndStagesArchiveAndReusesCache()
    {
        var root = Path.Combine(Path.GetTempPath(), "gaya-csharp-" + Guid.NewGuid().ToString("N"));
        try
        {
            var bytes = Archive("folder/DotRush.dll");
            var handler = new Handler(bytes);
            using var client = new HttpClient(handler);
            var installer = new ToolInstaller(client, root);
            var release = Release(bytes);
            var executable = await installer.InstallAsync(release, null, CancellationToken.None);
            Assert.Equal("contents", await File.ReadAllTextAsync(executable, TestContext.Current.CancellationToken));
            Assert.Equal(executable, await installer.InstallAsync(release, null, CancellationToken.None));
            Assert.Equal(1, handler.Count);
            Assert.Single(Directory.GetDirectories(Path.Combine(root, "dotrush")));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    /// <summary>A competing publication wins without losing the published executable or leaving staging files.</summary>
    [Fact]
    public async Task ReusesCompetingPublication()
    {
        var root = Path.Combine(Path.GetTempPath(), "gaya-csharp-" + Guid.NewGuid().ToString("N"));
        try
        {
            var bytes = Archive("DotRush.dll");
            var destination = Path.Combine(root, "dotrush", "test");
            using var client = new HttpClient(new Handler(bytes, () =>
            {
                Directory.CreateDirectory(destination);
                File.WriteAllText(Path.Combine(destination, "DotRush.dll"), "winner");
            }));
            var path = await new ToolInstaller(client, root).InstallAsync(Release(bytes), null, CancellationToken.None);
            Assert.Equal(Path.Combine(destination, "DotRush.dll"), path);
            Assert.Equal("winner", await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
            Assert.Single(Directory.GetDirectories(Path.Combine(root, "dotrush")));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    /// <summary>An archive without the expected executable cannot be published.</summary>
    [Fact]
    public async Task RejectsMissingExecutable()
    {
        var root = Path.Combine(Path.GetTempPath(), "gaya-csharp-" + Guid.NewGuid().ToString("N"));
        try
        {
            var bytes = Archive("other.dll");
            using var client = new HttpClient(new Handler(bytes));
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                new ToolInstaller(client, root).InstallAsync(Release(bytes), null, CancellationToken.None));
            Assert.Empty(Directory.GetDirectories(Path.Combine(root, "dotrush")));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    /// <summary>A competing incomplete cache entry cannot be mistaken for a completed installation.</summary>
    [Fact]
    public async Task RejectsIncompleteCompetingPublication()
    {
        var root = Path.Combine(Path.GetTempPath(), "gaya-csharp-" + Guid.NewGuid().ToString("N"));
        try
        {
            var bytes = Archive("DotRush.dll");
            using var client = new HttpClient(new Handler(bytes, () =>
                Directory.CreateDirectory(Path.Combine(root, "dotrush", "test"))));
            await Assert.ThrowsAnyAsync<IOException>(() =>
                new ToolInstaller(client, root).InstallAsync(Release(bytes), null, CancellationToken.None));
            Assert.Single(Directory.GetDirectories(Path.Combine(root, "dotrush")));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    /// <summary>Checksum mismatches and unsafe entries leave no published tool behind.</summary>
    [Fact]
    public async Task BadChecksumAndUnsafeArchiveLeaveNoPublishedTool()
    {
        var root = Path.Combine(Path.GetTempPath(), "gaya-csharp-" + Guid.NewGuid().ToString("N"));
        try
        {
            var bytes = Archive("../escape");
            using var client = new HttpClient(new Handler(bytes));
            var installer = new ToolInstaller(client, root);
            await Assert.ThrowsAsync<InvalidDataException>(() => installer.InstallAsync(Release(bytes) with { Sha256 = new string('0', 64) }, null, CancellationToken.None));
            await Assert.ThrowsAsync<InvalidDataException>(() => installer.InstallAsync(Release(bytes), null, CancellationToken.None));
            Assert.Empty(Directory.GetDirectories(Path.Combine(root, "dotrush")));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    /// <summary>Cancelling installation removes its staging directory before returning.</summary>
    [Fact]
    public async Task CancellationDoesNotPublish()
    {
        var root = Path.Combine(Path.GetTempPath(), "gaya-csharp-" + Guid.NewGuid().ToString("N"));
        try
        {
            var bytes = Archive("DotRush.dll");
            using var client = new HttpClient(new Handler(bytes));
            using var source = new CancellationTokenSource();
            source.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new ToolInstaller(client, root).InstallAsync(Release(bytes), null, source.Token));
            Assert.Empty(Directory.GetDirectories(Path.Combine(root, "dotrush")));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    /// <summary>Tar archives preserve nested file contents and are reused from the cache.</summary>
    [Theory]
    [InlineData("contents")]
    [InlineData("")]
    public async Task InstallsTarArchive(string contents)
    {
        var root = Path.Combine(Path.GetTempPath(), "gaya-csharp-" + Guid.NewGuid().ToString("N"));
        try
        {
            var bytes = TarArchive("folder/DotRush.dll", TarEntryType.RegularFile, contents);
            var handler = new Handler(bytes);
            using var client = new HttpClient(handler);
            var installer = new ToolInstaller(client, root);
            var release = Release(bytes) with { Tar = true };
            var path = await installer.InstallAsync(release, null, CancellationToken.None);
            Assert.Equal(contents, await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
            Assert.Equal(path, await installer.InstallAsync(release, null, CancellationToken.None));
            Assert.Equal(1, handler.Count);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    /// <summary>Tar traversal and symbolic links cannot publish a tool.</summary>
    [Theory]
    [InlineData("../outside", TarEntryType.RegularFile)]
    [InlineData("link", TarEntryType.SymbolicLink)]
    public async Task RejectsUnsafeTarEntries(string name, TarEntryType type)
    {
        var root = Path.Combine(Path.GetTempPath(), "gaya-csharp-" + Guid.NewGuid().ToString("N"));
        try
        {
            var bytes = TarArchive(name, type);
            using var client = new HttpClient(new Handler(bytes));
            var installer = new ToolInstaller(client, root);
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                installer.InstallAsync(Release(bytes) with { Tar = true }, null, CancellationToken.None));
            Assert.Empty(Directory.GetDirectories(Path.Combine(root, "dotrush")));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    static byte[] TarArchive(string name, TarEntryType type, string contents = "contents")
    {
        using var stream = new MemoryStream();
        using (var gzip = new GZipStream(stream, CompressionMode.Compress, true))
        using (var writer = new TarWriter(gzip))
        {
            var entry = new PaxTarEntry(type, name);
            if (type == TarEntryType.RegularFile)
            {
                entry.DataStream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(contents));
            }
            else
            {
                entry.LinkName = "target";
            }
            writer.WriteEntry(entry);
        }
        return stream.ToArray();
    }

    static ToolRelease Release(byte[] bytes) => new("dotrush", "test", "https://example.test/tool.zip",
        Convert.ToHexString(SHA256.HashData(bytes)), "DotRush.dll", false);

    static byte[] Archive(string name)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
        using (var writer = new StreamWriter(zip.CreateEntry(name).Open())) writer.Write("contents");
        return stream.ToArray();
    }

    sealed class Handler(byte[] data, Action? onSend = null) : HttpMessageHandler
    {
        public int Count { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Count++;
            onSend?.Invoke();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(data) });
        }
    }
}
