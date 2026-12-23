using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Wilco.FakePve;

/// <summary>
///     Simulated Windows Defender (Windows VMs): real-time protection enabled at the start; one VM in four
///     (no. % 4 = 3) has tamper protection: turning it off is ignored, as on Windows (code 5, state unchanged);
///     on a VM no. % 4 = 2, the change is applied but the QEMU agent "does not respond in time" (code 125, "got timeout"), to test the read-back.
/// </summary>
public sealed partial class FakePveState
{
    /// <summary>Windows VMs whose real-time protection has been turned off.</summary>
    private readonly ConcurrentDictionary<int, bool> _DefenderOff = new();

    private static bool DefenderTamper(int vmId) => vmId % 4 == 3;

    /// <summary>"defender-*" commands, or null if it is not one.</summary>
    internal FakeShellAnswer? DefenderSsh(string node, string? command)
    {
        if (command is null || !command.StartsWith("defender-", StringComparison.Ordinal) || Shell(node).Version < 37)
            return null;
        var space = command.IndexOf(' ', StringComparison.Ordinal);
        var word = space < 0 ? command : command[..space];
        var argument = space < 0 ? "" : command[(space + 1)..];
        var match = (word == "defender-set" ? DefenderSetRegex() : DefenderStatusRegex()).Match(argument);
        if (word is not ("defender-status" or "defender-set") || !match.Success)
            return Refused(command);
        var vmId = int.Parse(match.Groups["vm"].Value, CultureInfo.InvariantCulture);
        if (GuestProblem(node, vmId) is { } problem)
            return problem;
        if (!IsWindowsGuest(node, vmId))
            return new FakeShellAnswer(3, []) { Errors = [$"VM {vmId} : pas Windows"] };
        var tamper = DefenderTamper(vmId);
        if (word == "defender-set" && !tamper)
        {
            if (match.Groups["mode"].Value == "off")
                _DefenderOff[vmId] = true;
            else
                _DefenderOff.TryRemove(vmId, out _);
        }

        var on = !_DefenderOff.ContainsKey(vmId);
        string[] output = [$"rtp={(on ? 1 : 0)}", "svc=1", $"tamper={(tamper ? 1 : 0)}"];
        if (word == "defender-set" && vmId % 4 == 2)
            return new FakeShellAnswer(125, []) { Errors = [$"VM {vmId} qga command 'guest-exec-status' failed - got timeout"] };
        var reached = word != "defender-set" || on == (match.Groups["mode"].Value == "on");
        return new FakeShellAnswer(reached ? 0 : 5, output);
    }

    [GeneratedRegex("^(?<vm>[1-9][0-9]{2,8})$")]
    private static partial Regex DefenderStatusRegex();

    [GeneratedRegex("^(?<vm>[1-9][0-9]{2,8}):(?<mode>on|off)$")]
    private static partial Regex DefenderSetRegex();
}
