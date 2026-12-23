using System.Text.RegularExpressions;

namespace Wilco.FakePve;

/// <summary>
///     "dir-create /chemin" (SSH key script): folder of a "Directory" storage created on the node; already
///     there: "exists="; outside the allowed roots: refused (code 2), like the script.
/// </summary>
public sealed partial class FakePveState
{
    private readonly HashSet<string> _CreatedDirs = new(StringComparer.Ordinal);

    /// <summary>For the tests: does the folder exist on this node (created by "dir-create")?</summary>
    public bool HasDir(string node, string path)
    {
        lock (_Lock)
            return _CreatedDirs.Contains($"{node}:{path}");
    }

    internal FakeShellAnswer? DirCreateSsh(string node, string? command)
    {
        if (command is null || !command.StartsWith("dir-create", StringComparison.Ordinal))
            return null;
        var parts = command.Split(' ');
        if (Shell(node).Version < 63 || parts is not ["dir-create", var path] || !CreatableDirRegex().IsMatch(path)
            || path.Split('/').Any(s => s is "." or ".."))
            return Refused(command);
        lock (_Lock)
            return _CreatedDirs.Add($"{node}:{path}") ? new FakeShellAnswer(0, [$"created={path}"]) : new FakeShellAnswer(0, [$"exists={path}"]);
    }

    [GeneratedRegex(@"^/(mnt|media|srv|data|backup|var/lib/vz)(/[A-Za-z0-9_][A-Za-z0-9._-]{0,63}){1,8}$", RegexOptions.CultureInvariant)]
    private static partial Regex CreatableDirRegex();
}
