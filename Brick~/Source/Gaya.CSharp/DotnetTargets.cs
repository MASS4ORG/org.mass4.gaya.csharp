using System.Collections.Concurrent;
using System.Diagnostics;

namespace Gaya.CSharp;

/// <summary>Finds the file a project builds, which a debugger launches, by asking MSBuild; the answers are kept until the
/// project file changes.</summary>
/// <param name="dotnet">The dotnet executable to ask.</param>
internal sealed class DotnetTargets(string dotnet)
{
    readonly ConcurrentDictionary<string, (DateTime Stamp, string Path)> cache = new();

    /// <summary>The assembly a project builds, for the target framework it builds first when it has several.</summary>
    /// <param name="project">The project file.</param>
    /// <param name="cancellation">Stops the question.</param>
    /// <returns>The absolute path of the output, or null when MSBuild did not say.</returns>
    public async Task<string?> TargetPathAsync(string project, CancellationToken cancellation)
    {
        var stamp = File.GetLastWriteTimeUtc(project);
        if (cache.TryGetValue(project, out var known) && known.Stamp == stamp)
        {
            return known.Path;
        }

        var found = await AskAsync(project, null, cancellation);
        if (found.Path is not { Length: > 0 } && found.Frameworks is { Length: > 0 } frameworks)
        {
            var framework = frameworks.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)[^1];
            found = await AskAsync(project, framework, cancellation);
        }

        if (found.Path is not { Length: > 0 } path)
        {
            return null;
        }

        cache[project] = (stamp, path);
        return path;
    }

    /// <summary>Reads the properties out of the answer of <c>-getProperty</c>.</summary>
    /// <param name="output">The JSON MSBuild printed.</param>
    /// <returns>The target path and target frameworks it holds, each null or empty when it has none.</returns>
    internal static (string? Path, string? Frameworks) Parse(string output)
    {
        try
        {
            var start = output.IndexOf('{', StringComparison.Ordinal);
            if (start < 0 || JsonNode.Parse(output[start..]) is not JsonObject { } root
                || root["Properties"] is not JsonObject properties)
            {
                return (null, null);
            }

            return ((string?)properties["TargetPath"], (string?)properties["TargetFrameworks"]);
        }
        catch (JsonException)
        {
            return (null, null);
        }
    }

    async Task<(string? Path, string? Frameworks)> AskAsync(string project, string? framework, CancellationToken cancellation)
    {
        var info = new ProcessStartInfo(dotnet)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in new[] { "msbuild", project, "-getProperty:TargetPath", "-getProperty:TargetFrameworks", "-nologo" })
        {
            info.ArgumentList.Add(argument);
        }

        if (framework is not null)
        {
            info.ArgumentList.Add($"-property:TargetFramework={framework}");
        }

        using var process = Process.Start(info) ?? throw new InvalidOperationException("Could not run dotnet.");
        try
        {
            var errors = process.StandardError.ReadToEndAsync(cancellation);
            var output = await process.StandardOutput.ReadToEndAsync(cancellation);
            await process.WaitForExitAsync(cancellation);
            await errors;
            return process.ExitCode == 0 ? Parse(output) : (null, null);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(true);
            }
        }
    }
}
