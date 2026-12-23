namespace Wilco.FakePve;

/// <summary>
///     "iso-rename stockage:ancien:nouveau" (SSH key script): the ISO of the storage changes name on the node; code 3
///     if the storage does not have the iso content, if the ISO is missing or if the new name exists (like the script, without overwriting).
/// </summary>
public sealed partial class FakePveState
{
    internal FakeShellAnswer? IsoRenameSsh(string node, string? command)
    {
        if (command is null || !command.StartsWith("iso-rename", StringComparison.Ordinal))
            return null;
        var parts = command.Split(' ');
        if (Shell(node).Version < 60 || parts is not ["iso-rename", var arg] || arg.Split(':') is not [var id, var oldName, var newName]
            || !StorageIdRegex().IsMatch(id) || !IsoNameRegex().IsMatch(oldName) || !IsoNameRegex().IsMatch(newName))
            return Refused(command);
        lock (_Lock)
        {
            if (!_Storages.Any(s => s.Id == id && s.IsOn(node) && s.Accepts("iso")))
                return new FakeShellAnswer(3, []) { Errors = [$"storage {id}: no iso content on {node}"] };
            var from = $"{id}:iso/{oldName}";
            var to = $"{id}:iso/{newName}";
            var iso = _Isos.FirstOrDefault(i => i.VolId == from && i.IsOn(node));
            if (iso is null)
                return new FakeShellAnswer(3, []) { Errors = [$"ISO {oldName} absent from {id} on {node}"] };
            if (_Isos.Any(i => i.VolId == to && i.IsOn(node)))
                return new FakeShellAnswer(3, []) { Errors = [$"ISO {newName} already exists on {id}"] };
            _Isos[_Isos.IndexOf(iso)] = iso with { VolId = to };
            return new FakeShellAnswer(0, [$"renamed={to}"]);
        }
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,200}\.(?:iso|img)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex IsoNameRegex();
}
