using Wilco.Connecteur.Proxmox;
using Wilco.Connecteur.Zone;
using Wilco.Connecteur.Zone.Passkeys;
using Wilco.Contrats;

namespace Wilco.Api.Tests.Passkeys;

/// <summary>Signed scope bound to the action of the write, counted in executions, node without its guests.</summary>
[TestFixture]
public sealed class PorteeExecutionsTests
{
    private const string Alice = "oid-alice";
    private RegistrePortees _Portees = null!;

    [SetUp]
    public void SetUp() => _Portees = new RegistrePortees(TimeProvider.System);

    // --- Action bound to the write ---

    [TestCase("1113", "DELETE", "/nodes/pve1/qemu/104", false)]
    [TestCase("1173", "DELETE", "/nodes/pve1/qemu/104", true)]
    [TestCase("1120", "DELETE", "/nodes/pve1/lxc/201", true)]
    [TestCase("1113", "POST", "/nodes/pve1/qemu/104/status/reboot", true)]
    [TestCase("1113", "POST", "/nodes/pve1/qemu/104/status/stop", false)]
    [TestCase("1113", "PUT", "/nodes/pve1/qemu/104/config", false)]
    [TestCase("1211", "POST", "/nodes/pve1/lxc/201/status/start", true)]
    [TestCase("1151", "PUT", "/nodes/pve1/qemu/104/config", true)]
    [TestCase("2313", "DELETE", "/cluster/config/nodes/pve2", false)]
    [TestCase("2373", "DELETE", "/cluster/config/nodes/pve2", true)]
    [TestCase("1197", "POST", "/nodes/pve1/qemu/104/status/start", true)]
    public void GesteCompatible_WhenWriteMatchesOrNotTheClaimedGesture_ShouldBindIt(string geste, string verbe, string chemin, bool attendu) =>
        Assert.That(PorteePasskey.GesteCompatible(geste, new ProxmoxWrite(new HttpMethod(verbe), chemin, null)), Is.EqualTo(attendu));

    [Test]
    public void Consommer_WhenTargetedScopeAndAnotherVerbOnTheTarget_ShouldRefuse()
    {
        _Portees.Enregistrer(Portee(["1113"], ["qemu/104"], 3));

        Assert.Multiple(() =>
        {
            Assert.That(_Portees.Consommer(Ordre("11131.26A-1"), Ecriture("DELETE", "/nodes/pve1/qemu/104")), Is.EqualTo(CodesVeto.NonArme));
            Assert.That(_Portees.Consommer(Ordre("11131.26A-2"), Ecriture("POST", "/nodes/pve1/qemu/104/status/stop")), Is.EqualTo(CodesVeto.NonArme));
            Assert.That(_Portees.Consommer(Ordre("11131.26A-3"), Ecriture("POST", "/nodes/pve1/qemu/104/status/reboot")), Is.Null);
        });
    }

    [Test]
    public void Consommer_WhenScopeWithoutTargetsAndDestructiveWriteUnderAMildGesture_ShouldRefuse()
    {
        _Portees.Enregistrer(Portee(["1113"], [], 3));

        Assert.That(_Portees.Consommer(Ordre("11131.26A-1"), Ecriture("DELETE", "/nodes/pve1/qemu/104")), Is.EqualTo(CodesVeto.NonArme));
    }

    // --- Executions ---

    [Test]
    public void Consommer_WhenSameOperationNumberReplayedOnOtherGuests_ShouldCountEachGuest()
    {
        _Portees.Enregistrer(Portee(["1113"], [], 2));

        Assert.Multiple(() =>
        {
            Assert.That(_Portees.Consommer(Ordre("11131.26A-1"), Reboot(104)), Is.Null);
            Assert.That(_Portees.Consommer(Ordre("11131.26A-1"), Reboot(104)), Is.Null, "même invité : pas recompté");
            Assert.That(_Portees.Consommer(Ordre("11131.26A-1"), Reboot(105)), Is.Null, "2e invité : 2e exécution");
            Assert.That(_Portees.Consommer(Ordre("11131.26A-1"), Reboot(106)), Is.EqualTo(CodesPasskey.PorteeDepassee), "3e invité : au-delà de 2");
            Assert.That(_Portees.Actives(Alice, "dc-prod").Single().Faites, Is.EqualTo(2));
        });
    }

    [Test]
    public void Consommer_WhenBulkJobChainsWritesOnManyGuests_ShouldConsumeOneAsSigned()
    {
        _Portees.Enregistrer(Portee(["1197"], [], 1));
        var lie = _Portees.LierAuJob(Alice, "dc-prod", "11971.26A-7", "job-1", DateTimeOffset.UtcNow.AddHours(2));

        Assert.Multiple(() =>
        {
            Assert.That(lie, Is.Null);
            for (var vmid = 101; vmid <= 110; vmid++)
                Assert.That(_Portees.Consommer(Ordre("11971.26A-7", "job-1"), Reboot(vmid)), Is.Null, $"étape {vmid} du job groupé");
            Assert.That(_Portees.Consommer(Ordre("11971.26A-8", "job-1"), Reboot(111)), Is.EqualTo(CodesPasskey.PorteeDepassee), "autre n° dans le job");
            Assert.That(_Portees.Consommer(Ordre("11971.26A-9"), Reboot(112)), Is.EqualTo(CodesPasskey.PorteeDepassee), "hors job : portée de la personne usée");
        });
    }

    [Test]
    public void Consommer_WhenWriteNamesNoGuest_ShouldCountOncePerOperation()
    {
        _Portees.Enregistrer(Portee(["1131"], [], 1));

        Assert.Multiple(() =>
        {
            Assert.That(_Portees.Consommer(Ordre("11311.26A-1"), Ecriture("POST", "/nodes/pve1/vzdump")), Is.Null);
            Assert.That(_Portees.Consommer(Ordre("11311.26A-1"), Ecriture("POST", "/nodes/pve2/vzdump")), Is.Null, "même n°, sans invité : une exécution");
            Assert.That(_Portees.Consommer(Ordre("11311.26A-2"), Ecriture("POST", "/nodes/pve1/vzdump")), Is.EqualTo(CodesPasskey.PorteeDepassee));
        });
    }

    [Test]
    public void Consommer_WhenCreationGestureTouchesTheNewGuest_ShouldCountOnce()
    {
        _Portees.Enregistrer(Portee(["1172"], [], 1));

        Assert.Multiple(() =>
        {
            Assert.That(_Portees.Consommer(Ordre("11721.26A-1"), Ecriture("POST", "/nodes/pve1/qemu/9000/clone")), Is.Null);
            Assert.That(_Portees.Consommer(Ordre("11721.26A-1"), Ecriture("PUT", "/nodes/pve1/qemu/120/config")), Is.Null, "clone : la nouvelle VM fait partie de l'exécution");
        });
    }

    // --- Node without its guests ---

    [Test]
    public void Consommer_WhenNodeTargetAndWriteOnOneOfItsGuests_ShouldRefuse()
    {
        _Portees.Enregistrer(Portee(["2313", "1113"], ["nodes/pve1"], 3));

        Assert.Multiple(() =>
        {
            Assert.That(_Portees.Consommer(Ordre("23131.26A-1"), Ecriture("POST", "/nodes/pve1/status")), Is.Null, "le nœud lui-même");
            Assert.That(_Portees.Consommer(Ordre("11131.26A-2"), Reboot(104)), Is.EqualTo(CodesVeto.NonArme), "invité du nœud : pas signé");
        });
    }

    [Test]
    public void Consommer_WhenNodeAndGuestBothSigned_ShouldAcceptTheGuest()
    {
        _Portees.Enregistrer(Portee(["1113"], ["nodes/pve1", "qemu/104"], 1));

        Assert.That(_Portees.Consommer(Ordre("11131.26A-1"), Reboot(104)), Is.Null);
    }

    // --- Aides ---

    private static PorteePasskey Portee(IReadOnlyList<string> gestes, IReadOnlyList<string> cibles, int nombre) =>
        new("local", "dc-prod", Alice, gestes, cibles, nombre, DateTimeOffset.UtcNow.AddMinutes(30), null);

    private static Ordre Ordre(string numero, string? job = null)
    {
        var now = DateTimeOffset.UtcNow;
        return new Ordre(VersionsContrat.Courante, NumeroOrdre.Nouveau(), now, now.AddSeconds(30), "local", "dc-prod",
            new Emetteur(Alice, null, NatureEmetteur.Personne, job, numero), null, new Geste(GestesVeto.Armement, []));
    }

    private static ProxmoxWrite Ecriture(string verbe, string chemin) => new(new HttpMethod(verbe), chemin, null);

    private static ProxmoxWrite Reboot(int vmid) => Ecriture("POST", $"/nodes/pve1/qemu/{vmid}/status/reboot");
}
