using System.Diagnostics;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>"Move to": plan (route, room, ejections, refusals), argument and text of the "iso-move" verb, verb run with a fake pvesm.</summary>
[TestFixture]
public sealed class IsoMoveRulesTests
{
    private static IsoFileDto Iso(string storage, string name, long size, string node = "pve1", bool shared = true, string? url = null, params IsoUseDto[] used) =>
        new() { Storage = storage, Node = node, Shared = shared, VolId = $"{storage}:iso/{name}", Name = name, Size = size, SourceUrl = url, UsedBy = used };

    private static readonly IsoStorageDto[] _Storages =
    [
        new("local", "pve1", false, 100L << 30, 10L << 30), new("local", "pve2", false, 100L << 30, 10L << 30),
        new("nas-iso", "pve1", true, 1000L << 30, 100L << 30), new("nas-iso", "pve2", true, 1000L << 30, 100L << 30),
        new("smb-iso", "pve1", true, 100L << 30, 90L << 30), new("smb-iso", "pve2", true, 100L << 30, 90L << 30)
    ];

    [Test]
    public void Targets_ShouldListASharedStorageOnceAndALocalOneByNode()
    {
        var targets = IsoMoveRules.Targets(_Storages);
        Assert.That(targets.Select(t => t.Node is null ? t.Storage : $"{t.Storage}@{t.Node}"), Is.EqualTo(new[] { "nas-iso", "smb-iso", "local@pve1", "local@pve2" }));
        Assert.That(IsoMoveRules.FindTarget(_Storages, "local", "pve3"), Is.Null);
    }

    [Test]
    public void StillUsedBy_WhenAVmGotTheIsoInItsDriveAfterThePlan_ShouldNameItSoTheOriginalIsKept()
    {
        var moved = Iso("local", "debian.iso", 1, node: "pve1", shared: false);
        var fresh = new IsoLibraryDto
        {
            Files =
            [
                moved with { UsedBy = [new IsoUseDto(120, "web")] },
                Iso("local", "debian.iso", 1, "pve2", false, null, new IsoUseDto(130, "autre-noeud")),
                Iso("local", "autre.iso", 1, "pve1", false, null, new IsoUseDto(140, "autre-iso"))
            ]
        };
        Assert.Multiple(() =>
        {
            Assert.That(IsoMoveRules.StillUsedBy(fresh, moved), Is.EqualTo(new[] { "web" }), "seulement la copie déplacée, sur son nœud");
            Assert.That(IsoMoveRules.StillUsedBy(new IsoLibraryDto { Files = [moved] }, moved), Is.Empty);
        });
    }

    [Test]
    public void Plan_WhenSharedToShared_ShouldRunBySmallestFirstAndSkipTakenNamesAndTheSameStorage()
    {
        var library = new[] { Iso("nas-iso", "taken.iso", 1) };
        var chosen = new[] { Iso("local", "big.iso", 5L << 30), Iso("local", "small.iso", 1L << 30), Iso("local", "taken.iso", 1), Iso("nas-iso", "here.iso", 1) }
            .Select(f => f.Storage == "local" ? f with { Shared = false } : f).ToArray();
        var plan = IsoMoveRules.Plan(chosen, [.. library, .. chosen], _Storages, IsoMoveRules.FindTarget(_Storages, "nas-iso", null)!, false, 5);
        Assert.Multiple(() =>
        {
            Assert.That(plan.Running.Select(s => s.File.Name), Is.EqualTo(new[] { "small.iso", "big.iso" }), "plus petites d'abord");
            Assert.That(plan.Running.All(s => s is { Route: IsoMoveRoute.Script, RunOn: "pve1" }), Is.True);
            Assert.That(plan.Steps.Single(s => s.File.Name == "taken.iso").Reason, Is.EqualTo(IsoMoveReason.NameTaken), "jamais écrasée");
            Assert.That(plan.Steps.Single(s => s.File.Name == "here.iso").Reason, Is.EqualTo(IsoMoveReason.SameStorage));
            Assert.That(plan.Bytes, Is.EqualTo(6L << 30));
            Assert.That(plan.Fits, Is.True);
        });
    }

    [Test]
    public void Plan_WhenTheSameNameIsChosenTwice_ShouldCopyItOnceAndSkipTheOther()
    {
        var chosen = new[] { Iso("local", "a.iso", 1, "pve1", false), Iso("local", "a.iso", 1, "pve2", false) };
        var plan = IsoMoveRules.Plan(chosen, chosen, _Storages, IsoMoveRules.FindTarget(_Storages, "nas-iso", null)!, false, 5);
        Assert.That(plan.Steps.Select(s => s.Route), Is.EqualTo(new[] { IsoMoveRoute.Script, IsoMoveRoute.Skipped }));
        Assert.That(plan.Steps[0].RunOn, Is.EqualTo("pve1"));
    }

    [Test]
    public void Plan_WhenTheIsoIsInADrive_ShouldEjectOnlyWhenMoving()
    {
        var vm = new IsoUseDto(101, "test-02");
        var chosen = new[] { Iso("local", "a.iso", 1, "pve1", false, null, vm) };
        var target = IsoMoveRules.FindTarget(_Storages, "nas-iso", null)!;
        Assert.That(IsoMoveRules.Plan(chosen, chosen, _Storages, target, false, 5).Ejects, Is.EqualTo(new[] { vm }));
        Assert.That(IsoMoveRules.Plan(chosen, chosen, _Storages, target, true, 5).Ejects, Is.Empty, "Copier : l'original reste, le lecteur aussi");
    }

    [Test]
    public void Plan_WhenTheIsoIsOnlyOnAnotherNode_ShouldDownloadItAgainWithAKeptAddressElseRefuse()
    {
        var withUrl = Iso("local", "rocky.iso", 2, "pve2", false, "https://dl.example.org/rocky.iso") with { SourceChecksum = new string('a', 64) };
        var noSum = Iso("local", "debian.iso", 2, "pve2", false, "https://dl.example.org/debian.iso");
        var target = IsoMoveRules.FindTarget(_Storages, "local", "pve1")!;
        Assert.That(IsoMoveRules.Plan([noSum], [noSum], _Storages, target, false, 5).Steps[0].Route, Is.EqualTo(IsoMoveRoute.Refused), "déplacer sans somme : rien ne prouve la copie");
        Assert.That(IsoMoveRules.Plan([noSum], [noSum], _Storages, target, true, 5).Steps[0].Route, Is.EqualTo(IsoMoveRoute.Download), "copier : l'original reste");
        var without = Iso("local", "alma.iso", 1, "pve2", false);
        var plan = IsoMoveRules.Plan([withUrl, without], [withUrl, without], _Storages, IsoMoveRules.FindTarget(_Storages, "local", "pve1")!, false, 5);
        Assert.Multiple(() =>
        {
            Assert.That(plan.Steps.Single(s => s.File == withUrl) is { Route: IsoMoveRoute.Download, RunOn: "pve1" }, Is.True);
            Assert.That(plan.Steps.Single(s => s.File == without) is { Route: IsoMoveRoute.Refused, Reason: IsoMoveReason.OtherNode }, Is.True);
            Assert.That(plan.Bytes, Is.EqualTo(2), "un refus ne compte pas");
            Assert.That(IsoMoveRules.ManualCommand(without, plan.Target, "pve1"), Does.Contain("scp \"$(pvesm path local:iso/alma.iso)\" root@pve1:").And.Contain("sha256sum"));
        });
    }

    [Test]
    public void Missing_WhenTheTargetKeepsItsMargin_ShouldSayWhatIsLacking()
    {
        // smb-iso : 100 Go, 10 Go libres, marge 5 % = 5 Go → 5 Go copiables.
        var target = IsoMoveRules.FindTarget(_Storages, "smb-iso", null)!;
        Assert.Multiple(() =>
        {
            Assert.That(IsoMoveRules.Missing(5L << 30, target, 5), Is.Zero);
            Assert.That(IsoMoveRules.Missing(8L << 30, target, 5), Is.EqualTo(3L << 30));
            Assert.That(IsoMoveRules.Missing(8L << 30, target with { Total = 0 }, 5), Is.Zero, "taille inconnue : Proxmox et le script tranchent");
        });
    }

    [Test]
    public void Retype_WhenEveryIsoIsChosen_ShouldAskForTheTargetName()
    {
        var target = IsoMoveRules.FindTarget(_Storages, "nas-iso", null)!;
        Assert.Multiple(() =>
        {
            Assert.That(IsoMoveRules.NeedsRetype(14, 14), Is.True);
            Assert.That(IsoMoveRules.NeedsRetype(3, 14), Is.False);
            Assert.That(IsoMoveRules.NeedsRetype(1, 1), Is.False, "une seule ISO : pas de nom à retaper");
            Assert.That(IsoMoveRules.Retyped(" nas-iso ", target), Is.True);
            Assert.That(IsoMoveRules.Retyped("NAS-ISO", target), Is.False);
        });
    }

    [Test]
    public void Argument_ShouldCheckBothStoragesAndTheName()
    {
        Assert.Multiple(() =>
        {
            Assert.That(IsoMoveRules.Argument("local", "a.iso", "nas-iso"), Is.EqualTo("local:a.iso:nas-iso"));
            Assert.That(IsoMoveRules.Argument("local", "a.iso", "local"), Is.Null, "même stockage");
            Assert.That(IsoMoveRules.Argument("local", "../a.iso", "nas-iso"), Is.Null);
            Assert.That(IsoMoveRules.Argument("local", "a.iso", "nas iso"), Is.Null);
            Assert.That(NodeSshRules.MinVersion(NodeSshCommand.IsoMove), Is.EqualTo(63));
            Assert.That(NodeSshRules.Modifies(NodeSshCommand.IsoMove), Is.True, "veto d'armement et audit");
        });
    }

    [Test]
    public void Progress_ShouldReadTheScriptLines()
    {
        Assert.Multiple(() =>
        {
            Assert.That(IsoMoveRules.Progress("progress=50/200"), Is.EqualTo((50L, 200L)));
            Assert.That(IsoMoveRules.Progress("progress=x/200"), Is.Null);
            Assert.That(IsoMoveRules.Progress("copy=200"), Is.Null);
            Assert.That(IsoMoveRules.MovedChecksum("copy=1\nmoved=nas-iso:iso/a.iso sha256=" + new string('a', 64) + "\n"), Is.EqualTo(new string('a', 64)));
            Assert.That(IsoMoveRules.MovedChecksum("copy=1"), Is.Null);
        });
    }

    /// <summary>The verb never deletes the source: only the .part of its copy is erased; .part copy, sha256, trap, mv -n, progress every 10 s.</summary>
    [Test]
    public void Script_IsoMove_ShouldNeverRemoveTheSource()
    {
        var body = Body();
        var removals = body.Split('\n').Where(l => !l.TrimStart().StartsWith('#') && (l.Contains("rm ", StringComparison.Ordinal) || l.Contains("mv ", StringComparison.Ordinal)
                                                                                   || l.Contains("unlink", StringComparison.Ordinal))).ToList();
        Assert.Multiple(() =>
        {
            Assert.That(removals, Is.Not.Empty);
            Assert.That(removals.All(l => l.Contains("\"$im_part\"", StringComparison.Ordinal)), Is.True, string.Join('\n', removals));
            Assert.That(body, Does.Not.Contain("mv -n -- \"$im_from").And.Not.Contain("rm -f -- \"$im_from"));
            Assert.That(body, Does.Contain(".$im_name.part").And.Contain("sha256sum").And.Contain("trap ").And.Contain("mv -n --").And.Contain("im_tick % 10"));
        });
    }

    /// <summary>The verb run in a shell with a fake pvesm: copy verified (source kept), name taken, ISO missing, path, same storage.</summary>
    [Test]
    public void Script_IsoMove_WhenRun_ShouldCopyCheckAndKeepTheSource()
    {
        if (!File.Exists("/bin/sh") || File.Exists("/etc/pve/storage.cfg") || !OperatingSystem.IsLinux())
            Assert.Ignore("shell Linux sans Proxmox requis");
        var root = Directory.CreateTempSubdirectory("isomove-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "bin"));
            Directory.CreateDirectory(Path.Combine(root, "store/local/iso"));
            Directory.CreateDirectory(Path.Combine(root, "store/nas-iso/iso"));
            File.WriteAllText(Path.Combine(root, "store/local/iso/a.iso"), "AAAA");
            File.WriteAllText(Path.Combine(root, "store/local/iso/taken.iso"), "T1");
            File.WriteAllText(Path.Combine(root, "store/nas-iso/iso/taken.iso"), "T2");
            var pvesm = Path.Combine(root, "bin/pvesm");
            File.WriteAllText(pvesm, "#!/bin/sh\ncase \"$1\" in\n  status) echo 'Name Type Status'; echo 'local dir active'; echo 'nas-iso nfs active' ;;\n"
                                     + $"  path) st=${{2%%:*}}; echo \"{root}/store/$st/${{2#*:}}\" ;;\nesac\n");
            if (OperatingSystem.IsLinux())
                File.SetUnixFileMode(pvesm, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var harness = "set -eu\nset -f\nnode=test\nset -- ${SSH_ORIGINAL_COMMAND:-}\ncmd=${1:-}\narg=${2:-}\n"
                          + "refuse() { echo \"commande refusée : ${SSH_ORIGINAL_COMMAND:-}\" >&2; exit 2; }\ncase \"$cmd\" in\n  " + Body() + "\n  *) refuse ;;\nesac\n";

            (int Exit, string Output) Run(string command)
            {
                var info = new ProcessStartInfo("sh") { RedirectStandardOutput = true, RedirectStandardError = true };
                info.ArgumentList.Add("-c");
                info.ArgumentList.Add(harness);
                info.Environment["SSH_ORIGINAL_COMMAND"] = command;
                info.Environment["PATH"] = root + "/bin:" + Environment.GetEnvironmentVariable("PATH");
                using var process = Process.Start(info)!;
                var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
                process.WaitForExit();
                return (process.ExitCode, output);
            }

            var ok = Run("iso-move local:a.iso:nas-iso");
            var taken = Run("iso-move local:taken.iso:nas-iso");
            var missing = Run("iso-move local:zzz.iso:nas-iso");
            var same = Run("iso-move local:a.iso:local");
            var escape = Run("iso-move local:../a.iso:nas-iso");
            Assert.Multiple(() =>
            {
                Assert.That(ok.Exit, Is.Zero, ok.Output);
                Assert.That(ok.Output, Does.Contain("moved=nas-iso:iso/a.iso sha256="));
                Assert.That(File.ReadAllText(Path.Combine(root, "store/nas-iso/iso/a.iso")), Is.EqualTo("AAAA"));
                Assert.That(File.Exists(Path.Combine(root, "store/local/iso/a.iso")), Is.True, "la source n'est jamais supprimée par le script");
                Assert.That(Directory.GetFiles(Path.Combine(root, "store/nas-iso/iso"), "*.part", new EnumerationOptions { AttributesToSkip = 0 }), Is.Empty, "aucun .part laissé");
                Assert.That(taken.Exit, Is.EqualTo(3), taken.Output);
                Assert.That(File.ReadAllText(Path.Combine(root, "store/nas-iso/iso/taken.iso")), Is.EqualTo("T2"), "jamais écrasée");
                Assert.That(missing.Exit, Is.EqualTo(3), missing.Output);
                Assert.That(same.Exit, Is.EqualTo(3), "même stockage : refusé");
                Assert.That(escape.Exit, Is.EqualTo(2), escape.Output);
            });
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private static string Body()
    {
        var script = NodeSshRules.NodeScript().Replace("\r\n", "\n", StringComparison.Ordinal);
        var start = script.IndexOf("iso-move) ", StringComparison.Ordinal);
        return script[start..script.IndexOf("\n  shell) ", start, StringComparison.Ordinal)];
    }
}
