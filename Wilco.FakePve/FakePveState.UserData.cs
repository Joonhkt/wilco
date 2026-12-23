using System.Text;

namespace Wilco.FakePve;

/// <summary>
///     Free user-data of a VM (SSH key script): "snippet-user stockage:n°" reads the content in base64 on standard
///     input and puts it on a storage that takes the "snippets" content (code 3 otherwise, like the script); "snippet-user-remove" removes
///     that file only. The files put there are read back by the tests and by the cloud-init image ("cicustom" referencing a missing file: 500).
/// </summary>
public sealed partial class FakePveState
{
    /// <summary>User-data put in place: "node|storage|file" ("*" for a shared storage) → content.</summary>
    private readonly Dictionary<string, string> _UserData = new(StringComparer.Ordinal);

    /// <summary>"snippet-user" and "snippet-user-remove", or null if it is neither of them.</summary>
    internal FakeShellAnswer? UserDataSsh(string node, string? command, string? input)
    {
        if (command is null || !command.StartsWith("snippet-user", StringComparison.Ordinal) || command.StartsWith("snippet-agent", StringComparison.Ordinal))
            return null;
        var parts = command.Split(' ');
        if (Shell(node).Version < 56 || parts is not [var verb and ("snippet-user" or "snippet-user-remove"), var arg] || arg.Split(':') is not [var id, var vm]
            || !StorageIdRegex().IsMatch(id) || !int.TryParse(vm, out var vmId) || vmId < 100)
            return Refused(command);
        var file = $"wilco-{vmId}-user.yaml";
        lock (_Lock)
        {
            var storage = _Storages.FirstOrDefault(s => s.Id == id && s.IsOn(node));
            var key = $"{(storage?.Shared == true ? "*" : node)}|{id}|{file}";
            if (verb == "snippet-user-remove")
                return new FakeShellAnswer(0, [(_UserData.Remove(key) ? "removed=" : "absent=") + $"{id}:snippets/{file}"]);
            if (storage is null || !storage.Accepts("snippets"))
                return new FakeShellAnswer(3, []) { Errors = [$"storage {id}: no snippets content on {node}"] };
            string content;
            try
            {
                content = Encoding.UTF8.GetString(Convert.FromBase64String(input ?? ""));
            }
            catch (FormatException)
            {
                return Refused(command);
            }

            if (content.Length == 0 || content.Split('\n', 2)[0].TrimEnd('\r') != "#cloud-config")
                return new FakeShellAnswer(3, []) { Errors = ["refused: not a cloud-config user-data"] };
            _UserData[key] = content;
            return new FakeShellAnswer(0, [$"snippet={id}:snippets/{file}"]);
        }
    }

    /// <summary>User-data put in place for this VM on this storage, as seen from the node; null without it.</summary>
    public string? UserDataOf(string node, string storage, int vmId)
    {
        lock (_Lock)
            return _UserData.GetValueOrDefault($"{node}|{storage}|wilco-{vmId}-user.yaml") ?? _UserData.GetValueOrDefault($"*|{storage}|wilco-{vmId}-user.yaml");
    }
}
