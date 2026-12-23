namespace Wilco.FakePve;

/// <summary>
///     "iso-move source:nom:cible" (SSH key script): the ISO copied to the target storage as seen from the node, the source
///     kept (like the script, which never deletes it); code 3 if a storage does not have the iso content, if the ISO is missing or if the name exists
///     on the target.
/// </summary>
public sealed partial class FakePveState
{
    internal FakeShellAnswer? IsoMoveSsh(string node, string? command)
    {
        if (command is null || !command.StartsWith("iso-move", StringComparison.Ordinal))
            return null;
        var parts = command.Split(' ');
        if (Shell(node).Version < 63 || parts is not ["iso-move", var arg] || arg.Split(':') is not [var source, var name, var target]
            || !StorageIdRegex().IsMatch(source) || !StorageIdRegex().IsMatch(target) || !IsoNameRegex().IsMatch(name))
            return Refused(command);
        lock (_Lock)
        {
            if (source == target)
                return new FakeShellAnswer(3, []) { Errors = [$"same storage {source}"] };
            if (_Storages.FirstOrDefault(s => s.Id == target && s.IsOn(node) && s.Accepts("iso")) is not { } to
                || !_Storages.Any(s => s.Id == source && s.IsOn(node) && s.Accepts("iso")))
                return new FakeShellAnswer(3, []) { Errors = [$"storage {source} or {target}: no iso content on {node}"] };
            var iso = _Isos.FirstOrDefault(i => i.VolId == $"{source}:iso/{name}" && i.IsOn(node));
            if (iso is null)
                return new FakeShellAnswer(3, []) { Errors = [$"ISO {name} absent from {source} on {node}"] };
            var volId = $"{target}:iso/{name}";
            if (_Isos.Any(i => i.VolId == volId && i.IsOn(node)))
                return new FakeShellAnswer(3, []) { Errors = [$"ISO {name} already exists on {target}"] };
            _Isos.Add(iso with { VolId = volId, Storage = target, Node = to.Shared ? null : node });
            var sum = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(volId)));
            return new FakeShellAnswer(0, [$"copy={iso.Size}", $"progress={iso.Size}/{iso.Size}", "verify=sha256", $"moved={volId} sha256={sum}"]);
        }
    }
}
