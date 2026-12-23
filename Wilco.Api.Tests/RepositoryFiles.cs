namespace Wilco.Api.Tests;

/// <summary>
///     Repository root for the guard tests that read the sources (markup, style sheets, docs): a single lookup, shared
///     by all test classes (imported by default, see <c>Using Static</c> in Wilco.Api.Tests.csproj).
/// </summary>
public static class RepositoryFiles
{
    private static readonly Lazy<string> _Root = new(Find);

    /// <summary>Folder that holds Wilco.slnx, searched above the tests folder.</summary>
    public static string RepositoryRoot() => _Root.Value;

    /// <summary>
    ///     Reading a source "by its name" for a guard test. A component (<c>X.razor</c>) is read in full: its markup
    ///     then all its code files (<see cref="Component" />); its code-behind (<c>X.razor.cs</c>) is read with its other
    ///     partials (<see cref="ComponentCode" />). Any other file is read as is. That way a guard does not go blind the day
    ///     code leaves the <c>.razor</c> or a code-behind is split.
    /// </summary>
    public static string ReadSource(string path)
    {
        if (path.EndsWith(".razor", StringComparison.Ordinal))
            return Component(path);
        return IsMainCodeBehind(path) ? ComponentCode(path) : File.ReadAllText(path);
    }

    /// <summary>The whole component: <c>X.razor</c>, then <c>X.razor.cs</c> and every other <c>X.*.cs</c> partial of the same folder.</summary>
    public static string Component(string razorPath)
    {
        var razor = RazorPath(razorPath);
        var code = ComponentCode(razor);
        return code.Length == 0 ? File.ReadAllText(razor) : File.ReadAllText(razor) + "\n" + code;
    }

    /// <summary>The component's code only: <c>X.razor.cs</c> and every other <c>X.*.cs</c> partial, without the markup.</summary>
    public static string ComponentCode(string path) => string.Join("\n", ComponentCodeFiles(path).Select(File.ReadAllText));

    /// <summary>The component's code files (<c>X.razor.cs</c> first, then the other partials in name order).</summary>
    public static IReadOnlyList<string> ComponentCodeFiles(string path)
    {
        var razor = RazorPath(path);
        var folder = Path.GetDirectoryName(razor)!;
        if (!Directory.Exists(folder))
            return [];
        var main = razor + ".cs";
        return
        [
            .. Directory.GetFiles(folder, Path.GetFileNameWithoutExtension(razor) + ".*.cs")
                .OrderBy(f => !string.Equals(f, main, StringComparison.Ordinal))
                .ThenBy(f => f, StringComparer.Ordinal)
        ];
    }

    private static bool IsMainCodeBehind(string path) =>
        path.EndsWith(".razor.cs", StringComparison.Ordinal) && Path.GetFileName(path).Count(c => c == '.') == 2;

    private static string RazorPath(string path) =>
        path.EndsWith(".razor", StringComparison.Ordinal)
            ? path
            : Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileName(path).Split('.')[0] + ".razor");

    private static string Find()
    {
        for (var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Wilco.slnx")))
                return dir.FullName;
        }

        throw new DirectoryNotFoundException("Racine du dépôt (Wilco.slnx) introuvable au-dessus du dossier des tests.");
    }
}
