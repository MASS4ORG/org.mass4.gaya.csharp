using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;

namespace Gaya.CSharp;

internal sealed class ToolInstaller
{
    static readonly HttpClient SharedClient = new();
    readonly HttpClient client;
    readonly string root;
    readonly ToolDownloadProgress? progress;

    internal ToolInstaller(HttpClient? client = null, string? root = null, ToolDownloadProgress? progress = null)
    {
        this.client = client ?? SharedClient;
        this.root = root ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".gaya", "tools");
        this.progress = progress;
    }

    internal async Task<string> InstallAsync(ToolRelease release, IProgress<long>? progress, CancellationToken cancellation)
    {
        var parent = Path.Combine(root, release.Name);
        var destination = Path.Combine(parent, release.Version);
        var existing = FindExecutable(destination, release.Executable);
        if (existing is not null)
        {
            return existing;
        }

        Directory.CreateDirectory(parent);
        var staging = Path.Combine(parent, ".stage-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            var archive = Path.Combine(staging, "archive");
            await DownloadAsync(release, archive, progress, cancellation);
            await VerifyAsync(release, archive, cancellation);
            var contents = Path.Combine(staging, "contents");
            Directory.CreateDirectory(contents);
            await ExtractAsync(archive, contents, release.Tar, cancellation);
            return Publish(contents, destination, release, cancellation);
        }
        finally
        {
            this.progress?.Complete(release.Title);
            Directory.Delete(staging, true);
        }
    }

    async Task DownloadAsync(ToolRelease release, string archive, IProgress<long>? progress, CancellationToken cancellation)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, release.Url);
        request.Headers.UserAgent.ParseAdd("Gaya-CSharp/0.1");
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation);
        response.EnsureSuccessStatusCode();
        this.progress?.Report(release.Title, 0, response.Content.Headers.ContentLength);
        await using var input = await response.Content.ReadAsStreamAsync(cancellation);
        await using var output = new FileStream(archive, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true);
        var buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = await input.ReadAsync(buffer, cancellation)) > 0)
        {
            await output.WriteAsync(buffer.AsMemory(0, read), cancellation);
            total += read;
            progress?.Report(total);
            this.progress?.Report(release.Title, total, response.Content.Headers.ContentLength);
        }
    }

    static async Task VerifyAsync(ToolRelease release, string archive, CancellationToken cancellation)
    {
        await using var file = File.OpenRead(archive);
        var hash = Convert.ToHexString(await SHA256.HashDataAsync(file, cancellation));
        if (!hash.Equals(release.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("Downloaded tool checksum does not match its pinned release.");
        }
    }

    static string Publish(string contents, string destination, ToolRelease release, CancellationToken cancellation)
    {
        var executable = FindExecutable(contents, release.Executable)
            ?? throw new InvalidDataException("Tool archive does not contain its expected executable.");
        if (!OperatingSystem.IsWindows() && release.Name == "netcoredbg")
        {
            File.SetUnixFileMode(executable, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        }

        cancellation.ThrowIfCancellationRequested();
        try
        {
            Directory.Move(contents, destination);
        }
        catch (IOException) when (FindExecutable(destination, release.Executable) is not null)
        {
            // Another resolver completed this installation first.
        }

        return FindExecutable(destination, release.Executable)!;
    }

    static string? FindExecutable(string directory, string name)
    {
        if (!Directory.Exists(directory))
        {
            return null;
        }

        return Directory.EnumerateFiles(directory, name, SearchOption.AllDirectories).SingleOrDefault();
    }

    internal static string SafePath(string root, string entry)
    {
        if (Path.IsPathRooted(entry) || entry.Contains('\\', StringComparison.Ordinal) || entry.Contains(':', StringComparison.Ordinal))
        {
            throw new InvalidDataException("Unsafe archive path.");
        }

        var prefix = Path.GetFullPath(root) + Path.DirectorySeparatorChar;
        var path = Path.GetFullPath(Path.Combine(root, entry));
        if (!path.StartsWith(prefix, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
        {
            throw new InvalidDataException("Unsafe archive path.");
        }

        return path;
    }

    static async Task ExtractAsync(string archive, string root, bool tar, CancellationToken cancellation)
    {
        if (tar)
        {
            await ExtractTarAsync(archive, root, cancellation);
        }
        else
        {
            await ExtractZipAsync(archive, root, cancellation);
        }
    }

    static async Task ExtractTarAsync(string archive, string root, CancellationToken cancellation)
    {
        await using var input = File.OpenRead(archive);
        await using var gzip = new GZipStream(input, CompressionMode.Decompress);
        using var reader = new TarReader(gzip);
        TarEntry? entry;
        while ((entry = await reader.GetNextEntryAsync(cancellationToken: cancellation)) is not null)
        {
            if (entry.EntryType is TarEntryType.Directory) continue;
            if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile))
            {
                throw new InvalidDataException("Unsupported archive entry.");
            }
            await WriteEntryAsync(root, entry.Name, entry.DataStream ?? Stream.Null, cancellation);
        }
    }

    static async Task ExtractZipAsync(string archive, string root, CancellationToken cancellation)
    {
        using var zip = ZipFile.OpenRead(archive);
        foreach (var entry in zip.Entries)
        {
            cancellation.ThrowIfCancellationRequested();
            if (entry.FullName.EndsWith('/')) continue;
            if (((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000)
            {
                throw new InvalidDataException("Archive symbolic links are not supported.");
            }
            await using var input = entry.Open();
            await WriteEntryAsync(root, entry.FullName, input, cancellation);
        }
    }

    static async Task WriteEntryAsync(string root, string name, Stream input, CancellationToken cancellation)
    {
        var path = SafePath(root, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true);
        await input.CopyToAsync(output, cancellation);
    }
}
