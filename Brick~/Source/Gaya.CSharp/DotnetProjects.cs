using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Gaya.CSharp;

/// <summary>Reads which projects a .NET workspace has and which of them start as an application.</summary>
internal static partial class DotnetProjects
{
    /// <summary>The first solution of a folder, else its first project, as the .NET workspace kind chooses them.</summary>
    /// <param name="folder">The workspace folder.</param>
    /// <returns>The file, or null when the folder has neither.</returns>
    public static string? FirstTarget(string folder) =>
        DotnetWorkspaceKind.Solution(folder) ?? DotnetWorkspaceKind.Files(folder, "*.csproj").FirstOrDefault();

    /// <summary>The projects of a solution or project file that start as an application, in the solution's order.</summary>
    /// <param name="target">A solution file or a project file.</param>
    /// <returns>Absolute paths of the project files.</returns>
    public static IReadOnlyList<string> Runnable(string target) =>
        [.. Listed(target).Where(IsRunnable)];

    /// <summary>Whether a project builds an executable: an <c>Exe</c> or <c>WinExe</c> output, or a web or worker SDK.</summary>
    /// <param name="project">The project file.</param>
    /// <returns>False for a library, a project that cannot be read and a missing file.</returns>
    public static bool IsRunnable(string project)
    {
        try
        {
            var document = XDocument.Load(project);
            var types = document.Descendants().Where(static element => element.Name.LocalName == "OutputType")
                .Select(static element => element.Value.Trim()).ToList();
            if (types.Count > 0)
            {
                return types.Any(static type => type.Equals("Exe", StringComparison.OrdinalIgnoreCase)
                    || type.Equals("WinExe", StringComparison.OrdinalIgnoreCase));
            }

            return (string?)document.Root?.Attribute("Sdk") is "Microsoft.NET.Sdk.Web" or "Microsoft.NET.Sdk.Worker";
        }
        catch (Exception exception) when (exception is XmlException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>The C# projects of a solution or project file that exist.</summary>
    /// <param name="target">A solution file or a project file.</param>
    /// <returns>Absolute paths of the project files.</returns>
    public static IEnumerable<string> Listed(string target)
    {
        if (!File.Exists(target))
        {
            return [];
        }

        var directory = Path.GetDirectoryName(target)!;
        IEnumerable<string> paths = Path.GetExtension(target).ToLowerInvariant() switch
        {
            ".csproj" => [target],
            ".slnx" => FromXml(target),
            ".sln" => FromText(target),
            _ => [],
        };
        return paths.Where(static path => path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
            .Select(path => Path.GetFullPath(path.Replace('\\', '/'), directory)).Where(File.Exists).Distinct();
    }

    static IEnumerable<string> FromXml(string solution)
    {
        try
        {
            return [.. XDocument.Load(solution).Descendants().Where(static element => element.Name.LocalName == "Project")
                .Select(static element => (string?)element.Attribute("Path")).OfType<string>()];
        }
        catch (Exception exception) when (exception is XmlException or IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    static IEnumerable<string> FromText(string solution)
    {
        try
        {
            return [.. SolutionProject().Matches(File.ReadAllText(solution)).Select(static match => match.Groups["path"].Value)];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    [GeneratedRegex("""^\s*Project\("\{[^}]*\}"\)\s*=\s*"[^"]*"\s*,\s*"(?<path>[^"]+)"\s*,""", RegexOptions.Multiline)]
    private static partial Regex SolutionProject();
}
