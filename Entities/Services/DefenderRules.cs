using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Models;

namespace Entities.Services;

/// <summary>Windows Defender of a VM: reading of the SSH key script output and argument of "defender-set".</summary>
public static partial class DefenderRules
{
    /// <summary>Output of "defender-status" or "defender-set" ("rtp=1", "svc=1", "tamper=0"); unknown state if "rtp" is missing.</summary>
    public static DefenderReading Parse(string? output)
    {
        bool? realTime = null;
        var service = false;
        var tamper = false;
        foreach (var raw in (output ?? "").Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("rtp=", StringComparison.Ordinal))
                realTime = Flag(line[4..]);
            else if (line.StartsWith("svc=", StringComparison.Ordinal))
                service = Flag(line[4..]) == true;
            else if (line.StartsWith("tamper=", StringComparison.Ordinal))
                tamper = Flag(line[7..]) == true;
        }

        var state = realTime switch { true => DefenderState.Active, false => DefenderState.Disabled, null => DefenderState.Unknown };
        return new DefenderReading(state, service, tamper);
    }

    private static bool? Flag(string value) => value switch { "1" => true, "0" => false, _ => null };

    /// <summary>Script exit codes when the QEMU agent is absent (125) or does not answer in time (124, "timeout"): "agent missing or silent".</summary>
    public static bool IsAgentExit(int? exitCode) => exitCode is 124 or 125;

    /// <summary>
    ///     The QEMU agent was queried but did not answer in time (124, or 125 with "timeout": <c>guest-exec-status</c> timing out during
    ///     <c>Set-MpPreference</c>): the agent is there, the change may have been applied. Not a missing agent.
    /// </summary>
    public static bool IsAgentTimeout(int? exitCode, string? stderr) =>
        exitCode == 124 || (exitCode == 125 && (stderr ?? "").Contains("timeout", StringComparison.OrdinalIgnoreCase));

    /// <summary>Argument of "defender-set": "101:on" or "101:off"; null for an invalid VM number (nothing is sent).</summary>
    public static string? SetArgument(int vmId, bool enable) =>
        vmId is < 100 or > 999_999_999 ? null : string.Create(CultureInfo.InvariantCulture, $"{vmId}:{(enable ? "on" : "off")}");

    /// <summary>Same check as the script: "number:on" or "number:off", nothing else.</summary>
    public static bool IsSetArgument(string? argument) => argument is not null && SetArgumentRegex().IsMatch(argument);

    /// <summary>The wanted state is reached.</summary>
    public static bool Reached(DefenderReading reading, bool enable) =>
        reading.State == (enable ? DefenderState.Active : DefenderState.Disabled);

    /// <summary>Turning off ignored by Windows: tamper protection is on and the protection is still running.</summary>
    public static bool BlockedByTamper(DefenderReading reading, bool enable) =>
        !enable && reading.TamperProtected && reading.State == DefenderState.Active;

    [GeneratedRegex("^[1-9][0-9]{2,8}:(on|off)\\z", RegexOptions.CultureInvariant)]
    private static partial Regex SetArgumentRegex();
}
