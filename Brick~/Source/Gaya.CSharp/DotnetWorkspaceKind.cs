namespace Gaya.CSharp;

/// <summary>A folder with a .NET solution or project at its top level, which publishes the solution for the C# tooling.</summary>
public sealed class DotnetWorkspaceKind(IWorkspaceContext context) : IWorkspaceKind
{
    /// <summary>The identifier of the .NET workspace kind.</summary>
    public const string KindId = "gaya.dotnet";

    /// <summary>The score of a folder with a solution file, above a folder with only a project file.</summary>
    public const int SolutionScore = 50;

    /// <summary>The score of a folder with a project file and no solution file.</summary>
    public const int ProjectScore = 40;

    /// <inheritdoc />
    public string Id => KindId;

    /// <inheritdoc />
    public string DisplayName => ".NET";

    /// <inheritdoc />
    public int Detect(string folder)
    {
        if (!Directory.Exists(folder))
        {
            return 0;
        }

        return Solution(folder) is not null ? SolutionScore : Files(folder, "*.csproj").Any() ? ProjectScore : 0;
    }

    /// <inheritdoc />
    public bool CanHandOver(IWorkspaceKind next) => true;

    /// <inheritdoc />
    public void Open(WorkspaceOpenRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var properties = new Dictionary<string, string>();
        if (Chosen(request) is { } file)
        {
            properties[WorkspaceProperties.DotnetSolution] = file;
        }

        (context as IWorkspaceContextWriter)?.Set(request.Folder, properties);
    }

    // The file the user named wins when it is a solution; otherwise the folder's first solution, then its first project.
    static string? Chosen(WorkspaceOpenRequest request) =>
        request.File is { } named && IsSolution(named)
            ? named
            : Solution(request.Folder) ?? Files(request.Folder, "*.csproj").FirstOrDefault();

    internal static string? Solution(string folder) =>
        Files(folder, "*.slnx").FirstOrDefault() ?? Files(folder, "*.sln").FirstOrDefault();

    static bool IsSolution(string file) =>
        Path.GetExtension(file) is { } extension
        && (extension.Equals(".sln", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".slnx", StringComparison.OrdinalIgnoreCase));

    // Sorted, so the choice among several files does not depend on the file system's enumeration order.
    internal static IEnumerable<string> Files(string folder, string pattern) =>
        Directory.EnumerateFiles(folder, pattern, SearchOption.TopDirectoryOnly).Order(StringComparer.OrdinalIgnoreCase);
}
