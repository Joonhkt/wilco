using System.Collections.Concurrent;

namespace Wilco.FakePve;

/// <summary>
///     Simulated Windows Update (Windows VMs): pending KBs derived from the VM number, installed KB by KB, then
///     reboot requested. KBs of the system the agent returns (<see cref="FakeSoftware.WindowsOs" />: Windows Server 2022 or 2012 R2). Four
///     cases according to the number (number % 4): 3, with winget, one more KB after the first reboot (two reboots in total); 0, without
///     winget, the WinRE KB failing (0x80070643); 1, Windows Update disabled by a group policy (0x8024002E); 2, the QEMU agent
///     does not come back after the reboot.
/// </summary>
public sealed partial class FakePveState
{
    private sealed record FakeKb(string Id, string? Kb, string Title, string Categories, int SizeMb, int Type, bool Msrc);

    private const string Sec = "0fa1201d-4330-4fa8-8ae9-b877473b6441";
    private const string Crit = "e6cf1350-c01b-414d-a61f-263d14d133b4";
    private const string Defs = "e0789628-ce08-4437-be74-2495b842f43b";
    private const string Tools = "b4832bd8-e735-4761-8daf-37f882276dab";
    private const string Upd = "cd5ffd1e-e932-4e3a-bf74-18bf0b1bbd83";
    private const string Drv = "ebfc1fc5-71a4-4f7b-9aca-3b9a503104a0";
    private const string Upg = "3689bdc8-b205-4af4-8d4a-a63924c5e9d5";

    /// <summary>KBs already installed per Windows VM, and the time of the last pass that requested a reboot.</summary>
    private readonly ConcurrentDictionary<int, HashSet<string>> _KbDone = new();

    private readonly ConcurrentDictionary<int, DateTimeOffset> _WinRebootAsked = new();

    private bool IsWindowsGuest(string node, int vmId)
    {
        lock (_Lock)
            return _Guests.FirstOrDefault(g => g.VmId == vmId && g.Node == node) is { } g && IsWindows(g);
    }

    /// <summary>Case 2: the QEMU agent does not come back after a reboot requested by Windows Update.</summary>
    private bool AgentSilent(FakeGuest g) =>
        IsWindows(g) && g.VmId % 4 == 2 && _WinRebootAsked.TryGetValue(g.VmId, out var asked) && g.StartedAt > asked;

    /// <summary>Tests: resets a Windows VM (no KB installed, no reboot requested), so its QEMU agent answers again.</summary>
    internal void ResetWindowsUpdate(int vmId)
    {
        _KbDone.TryRemove(vmId, out _);
        _WinRebootAsked.TryRemove(vmId, out _);
    }

    /// <summary>KBs offered to a Windows VM (before those already installed): pass 2 (number % 4 = 3) adds one (WinRE).</summary>
    private List<FakeKb> WindowsKbs(int vmId)
    {
        var server = vmId % 4 == 0;
        // Same system as the software inventory: never a Windows 11 KB on a VM seen as Windows Server.
        var r2 = FakeSoftware.WindowsOs(vmId).Version == "2012";
        var os = r2 ? "Windows Server 2012 R2" : "Windows Server 2022 (21H2)";
        List<FakeKb> all = server
            ?
            [
                new("a1", "KB5068787", $"2026-10 Mise à jour cumulative pour {os}", Sec, 412, 1, true),
                new("a2", "KB5066139", "2026-10 Mise à jour cumulative de .NET Framework 3.5 et 4.8", Sec, 64, 1, true),
                new("a3", "KB5068790", "Mise à jour de la pile de maintenance", Crit, 16, 1, false),
                new("a4", "KB5034439", "Mise à jour de l'environnement de récupération Windows (WinRE)", Sec, 31, 1, true),
                new("a5", "KB2267602", "Microsoft Defender Antivirus, renseignements 1.441.212.0", Defs, 96, 1, false)
            ]
            :
            [
                new("b1", "KB5068861", $"2026-10 Mise à jour cumulative pour {os}", Sec, 812, 1, true),
                new("b2", "KB5066131", "2026-10 Mise à jour cumulative de .NET Framework 3.5 et 4.8", Sec, 71, 1, true),
                new("b3", "KB5067036", "Mise à jour de la pile de maintenance", Crit, 22, 1, false),
                new("b4", "KB2267602", "Microsoft Defender Antivirus, renseignements 1.441.212.0", Defs, 96, 1, false),
                new("b5", "KB890830", "Outil de suppression de logiciels malveillants x64, v5.142", Tools, 78, 1, false),
                new("b6", "KB4052623", "Mise à jour de la plateforme Microsoft Defender", Upd, 14, 1, false),
                new("c7a1d2e3-0000-4000-8000-000000000001", null, "Intel Corporation, System, 10.0.119.4", Drv, 2, 2, false)
            ];
        // Upgrade offered by Windows Update to Windows Server 2022 only.
        if (!server && !r2)
            all.Add(new FakeKb("c7a1d2e3-0000-4000-8000-000000000002", null, "Mise à niveau vers Windows Server 2025", Upg, 3900, 1, false));
        var done = _KbDone.GetValueOrDefault(vmId);
        // Number % 4 = 3: after the first reboot, the WinRE update appears (pass 2).
        if (!server && done is not null && done.Contains("b1"))
            all.Add(new FakeKb("b9", "KB5068949", "Mise à jour de l'environnement de récupération Windows (WinRE)", Sec, 31, 1, true));
        if (done is null)
            return all;
        lock (done)
            return [.. all.Where(k => !done.Contains(k.Id) || (server && k.Kb == "KB5034439"))];
    }

    private static readonly string[] _WingetTable =
    [
        "Name                Id                       Version  Available Source",
        "----------------------------------------------------------------------",
        "7-Zip 24.08 (x64)   7zip.7zip                24.08    25.01     winget",
        "Notepad++ (64-bit)  Notepad++.Notepad++      8.7.1    8.8.6     winget",
        "Google Chrome       Google.Chrome            141.0.1  142.0.2   winget",
        "3 upgrades available."
    ];

    /// <summary>"pkg-pending" of a Windows VM: pending KBs, policy, reboot outstanding, winget.</summary>
    private List<string> WindowsPending(int vmId)
    {
        var lines = new List<string> { "tool=windows" };
        if (vmId % 4 == 1)
        {
            lines.Add("wugpo=DisableWindowsUpdateAccess");
            lines.Add("wuerr=0x8024002E");
            lines.Add("winget=0");
            return lines;
        }

        lines.AddRange(WindowsKbs(vmId).Select(k => $"wu={k.Id}|{k.Kb}|{k.Title}|{k.Categories}|{k.SizeMb}|{k.Type}|{(k.Msrc ? 1 : 0)}"));
        if (_WinRebootAsked.TryGetValue(vmId, out var asked) && !(Guest(vmId)?.StartedAt > asked))
            lines.Add("reboot=1");
        if (vmId % 4 == 3)
        {
            lines.Add("winget=1");
            lines.AddRange(_WingetTable.Select(l => "wg=" + l));
        }
        else
            lines.Add("winget=0");
        return lines;
    }

    /// <summary>"pkg-update" of a Windows VM: one pass (search, download, installation KB by KB) or winget, in the script format.</summary>
    private FakeShellAnswer WindowsUpdate(int vmId, string runId, string mode, string[] extra)
    {
        if (vmId % 4 == 1)
            return StartRun(vmId, runId, "windows", ["Microsoft.Update.Session: search IsInstalled=0 and IsHidden=0",
                "error 0x8024002E Windows Update est désactivé par une stratégie de groupe.", "== fin code=2 reboot=0"], 2, false, "");
        if (mode == "winget")
        {
            List<string> apps = vmId % 4 == 3
                ? ["winget upgrade --all", "Found 7-Zip [7zip.7zip] Version 25.01", "Successfully installed", "Found Notepad++ [Notepad++.Notepad++] Version 8.8.6",
                    "Successfully installed", "Found Google Chrome [Google.Chrome] Version 142.0.2", "Successfully installed", "== fin code=0 reboot=0"]
                : ["winget absent", "== fin code=3 reboot=0"];
            return StartRun(vmId, runId, "windows", apps, vmId % 4 == 3 ? 0 : 3, false, "");
        }

        var chosen = WindowsKbs(vmId).Where(k => extra.Contains(k.Id) || (k.Kb is { } kb && extra.Contains(kb))
                                                 || mode switch
                                                 {
                                                     "security" => k.Categories is Sec or Crit,
                                                     "pkg" => false,
                                                     _ => k.Type != 2 && k.Categories != Upg
                                                 }).ToList();
        var lines = new List<string>
        {
            $"history: {_KbDone.GetValueOrDefault(vmId)?.Count ?? 0} installed in the last 6 h", "Microsoft.Update.Session: search IsInstalled=0 and IsHidden=0",
            $"to install: {chosen.Count}"
        };
        if (chosen.Count > 0)
            lines.Add("download");
        var code = 0;
        string? why = null;
        var i = 0;
        foreach (var k in chosen)
        {
            i++;
            var failed = vmId % 4 == 0 && k.Kb == "KB5034439";
            var reboot = !failed && (k.Title.Contains("cumulative pour", StringComparison.Ordinal) || k.Kb == "KB5068949");
            if (failed)
                code = 1;
            else
                _KbDone.GetOrAdd(vmId, _ => []).Add(k.Id);
            if (reboot)
                why ??= k.Kb;
            lines.Add($"[{i}/{chosen.Count}] {k.Kb ?? "-"}  {k.Title}  {(failed ? "FAILED" : "installed")}  {(failed ? "0x80070643" : "0x00000000")}{(reboot ? "  reboot required" : "")}");
        }

        var rebootNeeded = why is not null;
        if (rebootNeeded)
            _WinRebootAsked[vmId] = Now;
        lines.Add($"== fin code={code} reboot={(rebootNeeded ? 1 : 0)} {why}".TrimEnd());
        return StartRun(vmId, runId, "windows", lines, code, rebootNeeded, why ?? "");
    }
}
