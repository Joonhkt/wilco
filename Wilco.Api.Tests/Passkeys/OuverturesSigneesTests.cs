using System.Security.Cryptography;
using System.Text;
using Entities.Models;
using Entities.Services;
using Wilco.Connecteur.Proxmox;
using Wilco.Connecteur.Zone;
using Wilco.Connecteur.Zone.Passkeys;
using Wilco.Contrats;

namespace Wilco.Api.Tests.Passkeys;

/// <summary>What the signature of a screen, a terminal or the files of a backup covers, and nothing else.</summary>
[TestFixture]
public sealed class OuverturesSigneesTests
{
    private const string Volume = "pbs:backup/vm/104/2026-10-23T04:22:13Z";
    private const string Hosts = "L2V0Yy9ob3N0cw==";
    private const string Session = "vncwebsocket?port=5900&vncticket=PVEVNC%3Aabc";
    private static readonly DateTimeOffset _Now = new(2026, 11, 20, 10, 0, 0, TimeSpan.Zero);

    [TestCase("open/screen", "qemu/104", "nodes/pve1/qemu/104/vncproxy", null, true)]
    [TestCase("open/terminal", "qemu/104", "nodes/pve1/qemu/104/termproxy", "serial0", true)]
    [TestCase("open/terminal", "lxc/104", "nodes/pve1/lxc/104/termproxy", null, true)]
    [TestCase("open/screen", "qemu/104", "nodes/pve1/qemu/104/termproxy", null, false)]
    [TestCase("open/terminal", "qemu/104", "nodes/pve1/qemu/104/vncproxy", null, false)]
    [TestCase("open/screen", "qemu/104", "nodes/pve1/qemu/105/vncproxy", null, false)]
    [TestCase("open/screen", "qemu/104", "nodes/pve1/lxc/104/vncproxy", null, false)]
    [TestCase("open/terminal", "qemu/104", "nodes/pve1/qemu/104/termproxy", "/dev/ttyS0", false)]
    [TestCase(null, "qemu/104", "nodes/pve1/qemu/104/vncproxy", null, false)]
    [TestCase(null, "qemu/104", "nodes/pve1/qemu/104/termproxy", null, false)]
    [TestCase(null, null, "nodes/pve1/qemu/104/vncproxy", null, false)]
    public void Couvre_WhenASessionIsRequested_ShouldFollowTheSignedKindAndGuest(string? kind, string? guest, string path, string? serial, bool expected)
    {
        var portee = Portee(guest?.StartsWith("lxc", StringComparison.Ordinal) == true ? "1291" : "1191", Targets(guest, kind));

        Assert.That(portee.Couvre(Ordre(portee.Gestes[0]), Post(path, serial is null ? [] : [new("serial", serial)]), _Now), Is.EqualTo(expected));
    }

    [TestCase("open/screen", "qemu/104", NatureFlux.Vnc, "nodes/pve1/qemu/104/", true)]
    [TestCase("open/terminal", "lxc/104", NatureFlux.Terminal, "nodes/pve1/lxc/104/", true)]
    [TestCase("open/screen", "qemu/104", NatureFlux.Terminal, "nodes/pve1/qemu/104/", false)]
    [TestCase("open/terminal", "qemu/104", NatureFlux.Vnc, "nodes/pve1/qemu/104/", false)]
    [TestCase("open/screen", "qemu/104", NatureFlux.Vnc, "nodes/pve1/qemu/105/", false)]
    [TestCase("open/terminal", "qemu/104", NatureFlux.Shell, "nodes/pve1/", false)]
    [TestCase(null, "qemu/104", NatureFlux.Vnc, "nodes/pve1/qemu/104/", false)]
    [TestCase(null, null, NatureFlux.Vnc, "nodes/pve1/qemu/104/", false)]
    public void Couvre_WhenAStreamIsRequested_ShouldFollowTheSignedKindAndGuest(string? kind, string? guest, NatureFlux nature, string path, bool expected)
    {
        var portee = Portee(guest?.StartsWith("lxc", StringComparison.Ordinal) == true ? "1291" : "1191", Targets(guest, kind));

        Assert.That(portee.Couvre(Flux(portee.Gestes[0], nature, path + Session), null, _Now), Is.EqualTo(expected));
    }

    // Example shared with the other core and the connectors: these exact bytes are signed.
    [Test]
    public void CibleFichier_WhenTheSharedExample_ShouldGiveItsFingerprint() =>
        Assert.That(OuvertureSignee.CibleFichier("pbs:backup/vm/104/2026-12-01T00:00:00Z", Hosts),
            Is.EqualTo("file/137305da3485b8ddaeeebb1732204f29110d84e290c23426626bae6aa8bbaa03"));

    // The signature of a screen opens that screen: never another write, a node command, a shell, a free-form command or an arming question.
    [Test]
    public void Couvre_WhenAnOpeningIsSigned_ShouldCoverNothingElse()
    {
        var portee = Portee("1191", ["qemu/104", "open/screen", "open/terminal"]);
        var ordre = Ordre("1191");

        Assert.Multiple(() =>
        {
            foreach (var path in new[] { "status/stop", "config", "vncwebsocket", "spiceproxy", "agent/exec" })
                Assert.That(portee.Couvre(ordre, Post("nodes/pve1/qemu/104/" + path), _Now), Is.False, path);
            Assert.That(portee.Couvre(ordre, new ProxmoxWrite(HttpMethod.Put, "nodes/pve1/qemu/104/vncproxy", null), _Now), Is.False, "autre méthode");
            Assert.That(portee.Couvre(ordre, Post("nodes/pve1/termproxy"), _Now), Is.False, "shell d'un nœud");
            Assert.That(portee.Couvre(ordre with { Corps = new CommandeNoeud("shell", "pve1", []) }, null, _Now), Is.False, "commande de nœud");
            Assert.That(portee.Couvre(ordre with { Corps = new Geste(GestesVeto.Armement, []) }, null, _Now), Is.False, "question d'armement");
            Assert.That(portee.CouvreCommande(ordre, new string('a', 64), "qemu/104", _Now), Is.False, "commande libre");
        });
    }

    [Test]
    public void Couvre_WhenAFileIsSigned_ShouldCoverThatFileOfThatBackupOnly()
    {
        var portee = Portee("1130", ["qemu/104", FileTarget(Volume, Hosts)]);
        bool Covers(string volume, string file, string storage = "pbs", string more = "&tar=0") =>
            portee.Couvre(Download("1130", volume, file, storage, more), null, _Now);

        Assert.Multiple(() =>
        {
            Assert.That(Covers(Volume, Hosts), Is.True);
            Assert.That(Covers(Volume, "L2V0Yy9zaGFkb3c="), Is.False, "autre fichier");
            Assert.That(Covers("pbs:backup/vm/104/2026-10-24T04:22:13Z", Hosts), Is.False, "autre sauvegarde");
            Assert.That(Covers(Volume, Hosts, "autre"), Is.False, "autre stockage");
            Assert.That(Covers(Volume, Hosts, more: "&filepath=" + Uri.EscapeDataString("L2V0Yy9zaGFkb3c=")), Is.False, "champ répété");
            Assert.That(Covers(Volume, Hosts, more: "&tar=0;filepath=L2V0Yy9zaGFkb3c="), Is.False, "séparateur caché");
            Assert.That(Covers(Volume, Hosts, more: "&other=1"), Is.False, "champ inconnu");
        });
    }

    // The guest is read in the volume: another one, or none that can be read, is refused even with the fingerprint of the file.
    [TestCase("pbs:backup/vm/104/2026-10-23T04:22:13Z", "qemu/104", "1130", true)]
    [TestCase("pbs:backup/ct/104/2026-10-23T04:22:13Z", "lxc/104", "1230", true)]
    [TestCase("pbs:backup/vzdump-qemu-104-2026_10_23-04_22_13.vma.zst", "qemu/104", "1130", true)]
    [TestCase("pbs:backup/vm/105/2026-10-23T04:22:13Z", "qemu/104", "1130", false)]
    [TestCase("pbs:backup/ct/104/2026-10-23T04:22:13Z", "qemu/104", "1130", false)]
    [TestCase("pbs:backup/104", "qemu/104", "1130", false)]
    [TestCase("pbs:iso/vm/104/x", "qemu/104", "1130", false)]
    [TestCase("pbs:backup/vm/104/2026\n", "qemu/104", "1130", false)]
    public void Couvre_WhenAFileIsSigned_ShouldReadTheGuestInTheVolume(string volume, string guest, string code, bool expected)
    {
        var portee = Portee(code, [guest, FileTarget(volume, Hosts)]);

        Assert.That(portee.Couvre(Download(code, volume, Hosts), null, _Now), Is.EqualTo(expected));
    }

    [TestCase("1130", true)]
    [TestCase("1132", true)]
    [TestCase("1191", false)]
    [TestCase("1113", false)]
    public void Couvre_WhenAFileIsSigned_ShouldOnlyServeTheTwoFileActions(string code, bool expected) =>
        Assert.That(Portee(code, ["qemu/104", FileTarget(Volume, Hosts)]).Couvre(Download(code, Volume, Hosts), null, _Now), Is.EqualTo(expected));

    [Test]
    public void Couvre_WhenNoFileIsSigned_ShouldRefuseTheDownload() =>
        Assert.That(Portee("1130", ["qemu/104"]).Couvre(Download("1130", Volume, Hosts), null, _Now), Is.False);

    // A job, or the scope of an API key (its actions, or its family "11"): never.
    [Test]
    public void Couvre_WhenTheScopeOrTheOrderIsNotAPersonOnScreen_ShouldRefuse()
    {
        var write = Post("nodes/pve1/qemu/104/vncproxy");
        string[] targets = ["qemu/104", "open/screen"];
        var job = Ordre("1191") with { Emetteur = Ordre("1191").Emetteur with { Job = "job-1" } };

        Assert.Multiple(() =>
        {
            Assert.That(Portee("1191", targets).Couvre(job, write, _Now), Is.False, "ordre d'un job");
            Assert.That((Portee("1191", targets) with { Job = "job-1" }).Couvre(job, write, _Now), Is.False, "portée d'un job");
            Assert.That(Portee("11", []).Couvre(Ordre("1191"), write, _Now), Is.False, "famille d'une clé d'API");
            Assert.That(Portee("11", []).GestesDe(Ordre("1191"), write, _Now), Is.Empty);
        });
    }

    // Direct action: it takes the number of the signed code, never the one of an ordinary arming.
    [Test]
    public void GestesDe_WhenTheOrderIsAnOpening_ShouldOnlyNameItsSignature()
    {
        var ordre = Ordre("1191") with { Emetteur = Ordre("1191").Emetteur with { NumeroOperation = null } };
        var write = Post("nodes/pve1/qemu/104/vncproxy");

        Assert.Multiple(() =>
        {
            Assert.That(Portee("1191", ["qemu/104", "open/screen"]).GestesDe(ordre, write, _Now), Is.EqualTo(new[] { "1191" }));
            Assert.That(Portee("1191", ["qemu/104"]).GestesDe(ordre, write, _Now), Is.Empty);
            Assert.That(Portee("1132", ["qemu/104", FileTarget(Volume, Hosts)]).GestesDe(Flux("1132", NatureFlux.Telechargement,
                Target(Volume, Hosts)), null, _Now), Is.EqualTo(new[] { "1132" }));
        });
    }

    [Test]
    public void EstBienFormee_WhenTheScopeNamesAnOpening_ShouldRequireOneGuestAndItsAction()
    {
        var file = FileTarget(Volume, Hosts);
        static bool Valid(string code, params string[] targets) => Portee(code, targets).EstBienFormee();

        Assert.Multiple(() =>
        {
            Assert.That(Valid("1191", "qemu/104", "open/screen"), Is.True);
            Assert.That(Valid("1291", "lxc/104", "open/screen", "open/terminal"), Is.True);
            Assert.That(Valid("1130", "qemu/104", file), Is.True);
            Assert.That(Valid("1232", "lxc/104", file), Is.True);
            Assert.That(Valid("1191", "open/screen"), Is.False, "sans machine");
            Assert.That(Valid("1191", "qemu/104", "qemu/105", "open/screen"), Is.False, "deux machines");
            Assert.That(Valid("1191", "lxc/104", "open/screen"), Is.False, "autre sorte de machine");
            Assert.That(Valid("1113", "qemu/104", "open/screen"), Is.False, "autre action");
            Assert.That(Valid("11", "qemu/104", "open/screen"), Is.False, "famille");
            Assert.That(Valid("1191", "qemu/104", file), Is.False, "fichier sous le code d'un écran");
            Assert.That(Valid("1130", "qemu/104", "open/screen"), Is.False, "écran sous le code d'un fichier");
            Assert.That(Valid("1130", "qemu/104", file, "open/screen"), Is.False, "mélange");
            Assert.That(Valid("1191", "nodes/pve1", "qemu/104", "open/screen"), Is.False, "nœud");
            Assert.That(Valid("1191", "qemu/104", "open/shell"), Is.False, "sorte inconnue");
            Assert.That(Valid("1130", "qemu/104", "file/" + new string('A', 64)), Is.False, "empreinte en majuscules");
            Assert.That((Portee("1191", ["qemu/104", "open/screen"]) with { Gestes = ["1191", "1113"] }).EstBienFormee(), Is.False, "deux actions");
            Assert.That((Portee("1191", ["qemu/104", "open/screen"]) with { Job = "job-1" }).EstBienFormee(), Is.False, "job");
        });
    }

    // Reconnection under the same signature: the ticket and its stream share a number and count once.
    [Test]
    public void Consommer_WhenTheTicketAndItsStreamShareANumber_ShouldCountOnce()
    {
        var registre = new RegistrePortees(TimeProvider.System);
        var portee = Portee("1191", ["qemu/104", "open/screen"]) with { Fin = DateTimeOffset.UtcNow.AddHours(1), NombreMax = 1 };
        registre.Enregistrer(portee);

        var ticket = registre.Consommer(Ordre("1191"), Post("nodes/pve1/qemu/104/vncproxy"));
        var stream = registre.Consommer(Flux("1191", NatureFlux.Vnc, "nodes/pve1/qemu/104/" + Session), null);
        var again = registre.Consommer(Ordre("1191", "11911.26A-2"), Post("nodes/pve1/qemu/104/vncproxy"));

        Assert.Multiple(() =>
        {
            Assert.That(ticket, Is.Null);
            Assert.That(stream, Is.Null);
            Assert.That(registre.Actives("oid-alice", "dc-prod").Single().Faites, Is.EqualTo(1));
            Assert.That(again, Is.EqualTo(CodesPasskey.PorteeDepassee));
        });
    }

    // One signature to put a file back: the file it reads and the writes of that action in that guest, under one number; nothing else.
    [Test]
    public void Consommer_WhenAFileIsPutBack_ShouldCoverTheReadAndTheWritesOnce()
    {
        var registre = new RegistrePortees(TimeProvider.System);
        registre.Enregistrer(Portee("1132", ["qemu/104", FileTarget(Volume, Hosts)]) with { Fin = DateTimeOffset.UtcNow.AddHours(1), NombreMax = 1 });
        string? Write(string path, CorpsOrdre? body = null) => registre.Consommer(body is null ? Ordre("1132") : Ordre("1132") with { Corps = body }, Post(path));
        string? WriteFile(string id) => Write($"nodes/pve1/qemu/{id}/agent/file-write", new Geste(GestesVm.EcrireFichier, [new("noeud", "pve1"), new("vmid", id)]));

        Assert.Multiple(() =>
        {
            Assert.That(registre.Consommer(Download("1132", Volume, "L2V0Yy9zaGFkb3c="), null), Is.EqualTo(CodesVeto.NonArme), "autre fichier");
            Assert.That(registre.Consommer(Download("1132", Volume, Hosts), null), Is.Null);
            Assert.That(WriteFile("104"), Is.Null);
            Assert.That(WriteFile("105"), Is.EqualTo(CodesVeto.NonArme), "autre VM");
            Assert.That(Write("nodes/pve1/qemu/104/agent/exec"), Is.EqualTo(CodesVeto.NonArme), "autre écriture");
            Assert.That(Write("nodes/pve1/qemu/104/vncproxy"), Is.EqualTo(CodesVeto.NonArme), "écran");
            Assert.That(registre.Actives("oid-alice", "dc-prod").Single().Faites, Is.EqualTo(1));
        });
    }

    // Files signed for a download write nothing.
    [Test]
    public void Couvre_WhenAFileIsSignedForADownload_ShouldRefuseTheWrites() =>
        Assert.That(Portee("1130", ["qemu/104", FileTarget(Volume, Hosts)]).Couvre(
            Ordre("1130") with { Corps = new Geste(GestesVm.EcrireFichier, [new("noeud", "pve1"), new("vmid", "104")]) }, Post("nodes/pve1/qemu/104/agent/file-write"), _Now), Is.False);

    [Test]
    public void ForBackupFileRestore_ShouldNameTheGuestAndTheFileAsSentToProxmox()
    {
        var plan = PasskeyPlan.ForBackupFileRestore(GuestType.Qemu, 104, Volume, "/etc/hosts");

        Assert.Multiple(() =>
        {
            Assert.That(plan.Gestures, Is.EqualTo(new[] { "1132" }));
            Assert.That(plan.Targets, Is.EqualTo(new[] { "qemu/104", FileTarget(Volume, Hosts) }));
            Assert.That(plan.Count, Is.EqualTo(1));
        });
    }

    // The signature of files never starts a job, even under the same code.
    [Test]
    public void LierAuJob_WhenOnlyFilesAreSigned_ShouldRefuse()
    {
        var registre = new RegistrePortees(TimeProvider.System);
        registre.Enregistrer(Portee("1132", ["qemu/104", FileTarget(Volume, Hosts)]) with { Fin = DateTimeOffset.UtcNow.AddHours(1) });

        Assert.That(registre.LierAuJob("oid-alice", "dc-prod", "11321.26A-1", "job-1", DateTimeOffset.UtcNow.AddHours(1)), Is.EqualTo(CodesVeto.NonArme));
    }

    private static string FileTarget(string volume, string file) =>
        "file/" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(volume + "\n" + file)));

    private static string[] Targets(params string?[] targets) => [.. targets.OfType<string>()];

    private static PorteePasskey Portee(string geste, IReadOnlyList<string> cibles) =>
        new("local", "dc-prod", "oid-alice", [geste], cibles, PorteePasskey.NombreLimite, _Now.AddHours(1), null);

    private static ProxmoxWrite Post(string path, params KeyValuePair<string, string?>[] form) => new(HttpMethod.Post, path, form);

    private static string Target(string volume, string file, string storage = "pbs", string more = "&tar=0") =>
        $"nodes/pve1/storage/{storage}/file-restore/download?volume={Uri.EscapeDataString(volume)}&filepath={Uri.EscapeDataString(file)}{more}";

    private static Ordre Download(string code, string volume, string file, string storage = "pbs", string more = "&tar=0") =>
        Flux(code, NatureFlux.Telechargement, Target(volume, file, storage, more));

    private static Ordre Flux(string code, NatureFlux nature, string cible) => Ordre(code) with { Corps = new OuvrirFlux(nature, cible, 0) };

    private static Ordre Ordre(string code, string? numero = null) =>
        new(VersionsContrat.Courante, NumeroOrdre.Nouveau(), _Now, _Now.AddSeconds(30), "local", "dc-prod",
            new Emetteur("oid-alice", "alice@example.com", NatureEmetteur.Personne, null, numero ?? (code.Length == 4 ? code : code + "91") + "1.26A-1"), "p",
            new Ecriture(CibleEcriture.Pve, "POST", "nodes/pve1/qemu/104/vncproxy", [], 20));
}
