using System.Text;
using Wilco.Api.Portail;
using Wilco.Connecteur.Zone;
using Wilco.Contrats;
using Entities.Models;
using Entities.Settings;

namespace Wilco.Api.Tests.Portail;

/// <summary>Restore from the portal: list of backups per server, judgement of the core, connector catalog.</summary>
[TestFixture]
public sealed class RestaurationPortailTests
{
    private const string Vzdump101 = "pbs-nas:backup/vzdump-qemu-101-2026_11_03-02_14_00.vma.zst";
    private const string Vzdump102 = "pbs-nas:backup/vzdump-qemu-102-2026_11_03-02_20_00.vma.zst";
    private const string Pbs101 = "pbs1:backup/vm/101/2026-11-02T02:12:00Z";
    private static readonly DateTimeOffset _Maintenant = new(2026, 11, 4, 12, 0, 0, TimeSpan.Zero);
    private static readonly IdentifiantsOpaques _Ids = new(new byte[32]);

    private static BackupCopyDto Copie(int vm, string volume, int jours, string dc = "dc1") =>
        new(dc, vm, _Maintenant.AddDays(-jours), 41L << 30, "pbs-nas", volume);

    // Created 30 days ago ("meta: ctime"): their backups of the last days are theirs.
    private static Dictionary<int, GuestCreation> Nees(params int[] vms) => vms.ToDictionary(v => v, _ => new GuestCreation(null, _Maintenant.AddDays(-30)));

    private static (PousseeVues Poussee, IReadOnlyDictionary<string, CibleClient> Carte) Construire(int max = 5) => VuesPortail.Construire(
    [
        new ClientPortail(VuesPortailTests.Client("alpha"), [VuesPortailTests.Vm(101, "alpha"), VuesPortailTests.Vm(102, "beta")],
            [Copie(101, Vzdump101, 1), Copie(101, Pbs101, 2), Copie(102, Vzdump102, 1)]) { Creations = Nees(101, 102) },
        new ClientPortail(VuesPortailTests.Client("beta"), [VuesPortailTests.Vm(101, "alpha"), VuesPortailTests.Vm(102, "beta")],
            [Copie(101, Vzdump101, 1), Copie(102, Vzdump102, 1)]) { Creations = Nees(101, 102) },
    ], _Ids, _Maintenant, new HashSet<GestePortail> { GestePortail.Restaurer }, max);

    private static DemandePortail Demande(string client, string serveur, Restauration? r, GestePortail geste = GestePortail.Restaurer) =>
        new(Guid.NewGuid().ToString("D"), client, serveur, geste, "marie@acme", _Maintenant, r);

    [Test]
    public void Construire_WhenBackupsRead_ShouldListOnlyThoseOfTheServerNewestFirstWithOpaqueIds()
    {
        var (poussee, carte) = Construire();

        var serveur = poussee.Vues[0].Serveurs.Single();
        Assert.Multiple(() =>
        {
            Assert.That(serveur.Sauvegardes!.Select(b => b.Creee), Is.EqualTo(new[] { _Maintenant.AddDays(-1), _Maintenant.AddDays(-2) }));
            Assert.That(serveur.Sauvegardes!.Select(b => b.Id), Has.All.Matches<string>(RegleSync.EstIdServeur));
            var json = Encoding.UTF8.GetString(SerialisationSync.Ecrire(poussee));
            Assert.That(json, Does.Not.Contain("pbs-nas").And.Not.Contain("vzdump").And.Not.Contain("pbs1"));
            Assert.That(carte[serveur.Id].Sauvegardes!.Values, Is.EquivalentTo(new[] { Vzdump101, Pbs101 }));
        });
    }

    [Test]
    public void Construire_WhenTwoClientsShareBackupsOfTheSameVmNumber_ShouldNeverShareBackupOrServerIds()
    {
        var (poussee, carte) = Construire();

        var a = poussee.Vues[0].Serveurs.Single();
        var b = poussee.Vues[1].Serveurs.Single();
        Assert.Multiple(() =>
        {
            Assert.That(a.Nom, Is.Not.EqualTo(b.Nom));
            Assert.That(carte[a.Id].Client, Is.EqualTo("alpha"));
            Assert.That(carte[b.Id].Client, Is.EqualTo("beta"));
            Assert.That(a.Sauvegardes!.Select(x => x.Id), Is.Not.SupersetOf(b.Sauvegardes!.Select(x => x.Id)));
        });
    }

    [Test]
    public void Construire_WhenMaximumSet_ShouldKeepOnlyTheNewest() =>
        Assert.That(Construire(1).Poussee.Vues[0].Serveurs.Single().Sauvegardes, Has.Count.EqualTo(1));

    [Test]
    public void Construire_WhenBackupVolumeBelongsToAnotherVm_ShouldDropIt()
    {
        var (poussee, _) = VuesPortail.Construire(
            [new ClientPortail(VuesPortailTests.Client("alpha"), [VuesPortailTests.Vm(101, "alpha")], [Copie(101, Vzdump102, 1)])], _Ids, _Maintenant);

        Assert.That(poussee.Vues[0].Serveurs.Single().Sauvegardes, Is.Empty);
    }

    // Number 101 reused (VM created yesterday); the backup from the day before yesterday is that of the old VM, never offered or
    // restored; unknown date or PBS snapshot also read by another datacenter: nothing; the connector refuses on its side.
    [Test]
    public void Construire_WhenVmNumberReusedOrCreationUnknownOrSnapshotShared_ShouldOfferOnlyBackupsMadeSinceCreation()
    {
        var vm = VuesPortailTests.Vm(101, "alpha");
        var copies = new[] { Copie(101, Vzdump101, 0), Copie(101, Pbs101, 2) };
        var hier = new GuestCreation(null, _Maintenant.AddDays(-1));
        var marge = TimeSpan.FromSeconds(60);
        var (_, carte) = VuesPortail.Construire([new ClientPortail(VuesPortailTests.Client("alpha"), [vm], copies) { Creations = new Dictionary<int, GuestCreation> { [101] = hier } }],
            _Ids, _Maintenant, marge: marge);
        var restaurer = Restauration("150", "101", Pbs101, "0", "srv1-restauration", "alpha", "0");

        Assert.Multiple(() =>
        {
            Assert.That(carte.Values.Single().Sauvegardes!.Values, Is.EqualTo(new[] { Vzdump101 }));
            Assert.That(SauvegardesServeur.De(copies, vm, null, marge, null), Is.Empty, "date de création inconnue");
            Assert.That(SauvegardesServeur.De(copies, vm, new GuestCreation(null, _Maintenant.AddDays(-30)), marge,
                SauvegardesServeur.Partagees([.. copies, new BackupCopyDto("dc2", 101, _Maintenant.AddDays(-2), 1, "pbs", "pbs:backup/vm/101/2026-11-02T02:12:00Z")])).Select(c => c.VolId),
                Is.EqualTo(new[] { Vzdump101 }), "instantané PBS vu dans un autre datacenter");
            Assert.That(CatalogueVm.Ecriture(restaurer, false, new Dictionary<string, ServiceVm>(), hier.Meta, marge), Is.Null, "connecteur : sauvegarde d'avant la création");
            Assert.That(CatalogueVm.Ecriture(restaurer, false, new Dictionary<string, ServiceVm>()), Is.Null, "connecteur : création illisible");
            Assert.That(CatalogueVm.CreationDeMeta("creation-qemu=9.0.2,ctime=1700000000"), Is.EqualTo(DateTimeOffset.FromUnixTimeSeconds(1700000000)));
        });
    }

    // Storage written by several datacenters: a volume not proven to be of the server is neither listed nor accepted, only counted as hidden.
    [Test]
    public void Construire_WhenTheOriginOfAVolumeIsNotProven_ShouldHideItAndCountIt()
    {
        var (poussee, carte) = VuesPortail.Construire([new ClientPortail(VuesPortailTests.Client("alpha"), [VuesPortailTests.Vm(101, "alpha")],
            [Copie(101, Vzdump101, 1), Copie(101, Pbs101, 2)]) { Creations = Nees(101), NonProuvees = new HashSet<string> { Vzdump101 } }], _Ids, _Maintenant);

        Assert.Multiple(() =>
        {
            Assert.That(carte.Values.Single().Sauvegardes!.Values, Is.EqualTo(new[] { Pbs101 }));
            Assert.That(poussee.Vues[0].Serveurs.Single().SauvegardesMasquees, Is.EqualTo(1));
        });
    }

    // "None" means none; backups hidden by the ownership rule are pushed as counted.
    [Test]
    public void Construire_WhenTheRuleHidesBackups_ShouldPushTheirCountInsteadOfLookingEmpty()
    {
        var vm = VuesPortailTests.Vm(101, "alpha");
        var copies = new[] { Copie(101, Vzdump101, 0), Copie(101, Pbs101, 2) };
        var marge = TimeSpan.FromSeconds(60);

        ServeurClient Pousse(IReadOnlyList<BackupCopyDto> sauvegardes, GuestCreation? creation) =>
            VuesPortail.Construire([new ClientPortail(VuesPortailTests.Client("alpha"), [vm], sauvegardes)
                { Creations = creation is null ? null : new Dictionary<int, GuestCreation> { [101] = creation } }], _Ids, _Maintenant, marge: marge)
                .Poussee.Vues[0].Serveurs.Single();

        var inconnue = Pousse(copies, null);
        var avant = Pousse(copies, new GuestCreation(null, _Maintenant.AddDays(-1)));
        Assert.Multiple(() =>
        {
            Assert.That((inconnue.Sauvegardes, inconnue.SauvegardesMasquees), Is.EqualTo((Array.Empty<SauvegardeClient>(), (int?)2)), "date de création inconnue : 2 cachées");
            Assert.That(avant.SauvegardesMasquees, Is.Null, "la sauvegarde d'une VM d'avant du même n° n'est pas la sienne : rien de caché");
            Assert.That(avant.Sauvegardes, Has.Count.EqualTo(1));
            Assert.That(Pousse([], null).SauvegardesMasquees, Is.Null, "aucune sauvegarde : « aucune »");
            Assert.That(SauvegardesServeur.Masquees(copies, vm, new GuestCreation(null, _Maintenant.AddDays(-30)), marge,
                SauvegardesServeur.Partagees([.. copies, new BackupCopyDto("dc2", 101, _Maintenant.AddDays(-2), 1, "pbs", "pbs:backup/vm/101/2026-11-02T02:12:00Z")])),
                Is.EqualTo(1), "instantané PBS vu dans un autre datacenter");
        });
    }

    [Test]
    public void Construire_WhenBackupsUnreadable_ShouldPushNoList() =>
        Assert.That(VuesPortail.Construire([new ClientPortail(VuesPortailTests.Client("alpha"), [VuesPortailTests.Vm(101, "alpha")])], _Ids, _Maintenant)
            .Poussee.Vues[0].Serveurs.Single().Sauvegardes, Is.Null);

    [Test]
    public void Juger_WhenCopyOfAKnownBackup_ShouldAcceptAndBuildTheCatalogueGestureFromTheCoreMap()
    {
        var (poussee, carte) = Construire();
        var serveur = poussee.Vues[0].Serveurs.Single();
        var sauvegarde = serveur.Sauvegardes![0].Id;

        var jugement = JugeDemandes.Juger(Demande("alpha", serveur.Id, new Restauration(sauvegarde, ModeRestauration.ACote, false)), carte,
            new HashSet<GestePortail> { GestePortail.Restaurer }, _Maintenant, TimeSpan.FromMinutes(10));

        Assert.That(jugement.Issue.Statut, Is.EqualTo(StatutDemande.Acceptee));
        var geste = JugeDemandes.AvecNoeud(jugement.Geste!, "pve1");
        Assert.Multiple(() =>
        {
            Assert.That(geste.Nom, Is.EqualTo(GestesVm.Restaurer));
            Assert.That(geste.Arguments.Single(a => a.Nom == GestesVm.Archive).Valeur, Is.EqualTo(Vzdump101));
            Assert.That(geste.Arguments.Single(a => a.Nom == GestesVm.Force).Valeur, Is.EqualTo("0"));
            Assert.That(geste.Arguments.Single(a => a.Nom == GestesVm.Nom).Valeur, Is.EqualTo("srv1-restauration"));
            Assert.That(geste.Arguments.Single(a => a.Nom == GestesVm.Pool).Valeur, Is.EqualTo("alpha"));
            Assert.That(geste.Arguments.Single(a => a.Nom == GestesVm.DemarrerApres).Valeur, Is.EqualTo("0"));
        });
    }

    // Older portal, which still has the box: started, the copy would take the addresses of its server.
    [Test]
    public void Juger_WhenTheCopyMustBeStarted_ShouldRefuse()
    {
        var (poussee, carte) = Construire();
        var serveur = poussee.Vues[0].Serveurs.Single();

        var jugement = JugeDemandes.Juger(Demande("alpha", serveur.Id, new Restauration(serveur.Sauvegardes![0].Id, ModeRestauration.ACote, true)), carte,
            new HashSet<GestePortail> { GestePortail.Restaurer }, _Maintenant, TimeSpan.FromMinutes(10));

        Assert.That((jugement.Issue.Statut, jugement.Issue.Code, jugement.Geste), Is.EqualTo((StatutDemande.Refusee, CodesDemande.CopieDemarree, (Geste?)null)));
    }

    [Test]
    public void Juger_WhenBackupBelongsToAnotherClientsServer_ShouldRefuse()
    {
        var (poussee, carte) = Construire();
        var monServeur = poussee.Vues[0].Serveurs.Single();
        var sauvegardeDeBeta = poussee.Vues[1].Serveurs.Single().Sauvegardes![0].Id;

        var jugement = JugeDemandes.Juger(Demande("alpha", monServeur.Id, new Restauration(sauvegardeDeBeta, ModeRestauration.ACote, false)), carte,
            new HashSet<GestePortail> { GestePortail.Restaurer }, _Maintenant, TimeSpan.FromMinutes(10));

        Assert.That((jugement.Issue.Statut, jugement.Issue.Code, jugement.Geste), Is.EqualTo((StatutDemande.Refusee, CodesDemande.SauvegardeInconnue, (Geste?)null)));
    }

    [Test]
    public void Juger_WhenServerOfAnotherClient_ShouldRefuseBeforeLookingAtBackups()
    {
        var (poussee, carte) = Construire();

        var jugement = JugeDemandes.Juger(Demande("alpha", poussee.Vues[1].Serveurs.Single().Id,
            new Restauration(poussee.Vues[1].Serveurs.Single().Sauvegardes![0].Id, ModeRestauration.ACote, false)), carte,
            new HashSet<GestePortail> { GestePortail.Restaurer }, _Maintenant, TimeSpan.FromMinutes(10));

        Assert.That(jugement.Issue.Code, Is.EqualTo(CodesDemande.ServeurInconnu));
    }

    [Test]
    public void Juger_WhenInPlaceWithWrongOrMissingName_ShouldRefuseAndWithTheRightNameBuildForceGesture()
    {
        var (poussee, carte) = Construire();
        var serveur = poussee.Vues[0].Serveurs.Single();
        var sauvegarde = serveur.Sauvegardes![0].Id;
        var permis = new HashSet<GestePortail> { GestePortail.Restaurer };
        Jugement Juger(string? nom) => JugeDemandes.Juger(Demande("alpha", serveur.Id, new Restauration(sauvegarde, ModeRestauration.SurPlace, false, nom)),
            carte, permis, _Maintenant, TimeSpan.FromMinutes(10));

        Assert.That(Juger(null).Issue.Code, Is.EqualTo(CodesDemande.Confirmation));
        Assert.That(Juger("SRV1").Issue.Code, Is.EqualTo(CodesDemande.Confirmation));
        var bon = Juger("srv1");
        Assert.Multiple(() =>
        {
            Assert.That(bon.Issue.Statut, Is.EqualTo(StatutDemande.Acceptee));
            Assert.That(bon.Geste!.Arguments.Single(a => a.Nom == GestesVm.Force).Valeur, Is.EqualTo("1"));
            Assert.That(bon.Geste.Arguments.Single(a => a.Nom == GestesVm.VmId).Valeur, Is.EqualTo(bon.Geste.Arguments.Single(a => a.Nom == GestesVm.Origine).Valeur));
        });
    }

    [Test]
    public void Juger_WhenRestoreNotAllowedByTheCoreSetting_ShouldRefuse()
    {
        var (poussee, carte) = Construire();
        var serveur = poussee.Vues[0].Serveurs.Single();

        var jugement = JugeDemandes.Juger(Demande("alpha", serveur.Id, new Restauration(serveur.Sauvegardes![0].Id, ModeRestauration.ACote, false)), carte,
            JugeDemandes.Permis("demarrer,arreter,redemarrer"), _Maintenant, TimeSpan.FromMinutes(10));

        Assert.That(jugement.Issue.Code, Is.EqualTo(CodesDemande.GesteInterdit));
    }

    [Test]
    public void Permis_WhenSettingDefault_ShouldNotIncludeRestore() =>
        Assert.That(JugeDemandes.Permis(PortailSettings.AllowedGestures.Default), Does.Not.Contain(GestePortail.Restaurer));

    // Connector: closed catalog.
    private static Geste Restauration(string vmid, string origine, string archive, string force, string nom, string pool, string demarrer = "0") => new(GestesVm.Restaurer,
    [
        new(GestesVm.Noeud, "pve1"), new(GestesVm.VmId, vmid), new(GestesVm.Origine, origine), new(GestesVm.Archive, archive), new(GestesVm.Force, force),
        new(GestesVm.Nom, nom), new(GestesVm.Pool, pool), new(GestesVm.DemarrerApres, demarrer),
    ]);

    private sealed record ProxmoxWriteLike(string Path, string Form);

    private static ProxmoxWriteLike? Ecrire(Geste geste) => CatalogueVm.Ecriture(geste, false, new Dictionary<string, ServiceVm>(), _Maintenant.AddDays(-30)) is { } w
        ? new ProxmoxWriteLike(w.Path, string.Join("&", (w.Form ?? []).Select(p => $"{p.Key}={p.Value}"))) : null;

    // Never started with its node: it has the addresses of its server. "1": order of an older core.
    [TestCase("0", "")]
    [TestCase("1", "&start=1")]
    public void Ecriture_WhenCopyOfTheVmsOwnBackup_ShouldPostANewVmWithPoolAndNameAndNeverForce(string demarrer, string fin)
    {
        var w = Ecrire(Restauration("150", "101", Vzdump101, "0", "srv1-restauration", "alpha", demarrer));

        Assert.That(w, Is.EqualTo(new ProxmoxWriteLike("nodes/pve1/qemu", $"vmid=150&archive={Vzdump101}&name=srv1-restauration&pool=alpha&onboot=0{fin}")));
    }

    [Test]
    public void Ecriture_WhenInPlace_ShouldPostSameVmidWithForceOnly()
    {
        var w = Ecrire(Restauration("101", "101", Pbs101, "1", "", ""));

        Assert.That(w, Is.EqualTo(new ProxmoxWriteLike("nodes/pve1/qemu", $"vmid=101&archive={Pbs101}&force=1")));
    }

    [TestCase("150", "101", Vzdump102, "0", "srv1-restauration", "alpha", TestName = "backup of another vm")]
    [TestCase("101", "101", Vzdump102, "1", "", "", TestName = "in place with another vms backup")]
    [TestCase("102", "101", Vzdump101, "1", "", "", TestName = "force over a vm that is not the origin")]
    [TestCase("101", "101", Vzdump101, "0", "copie", "alpha", TestName = "copy over the origin without force")]
    [TestCase("150", "101", "pbs-nas:backup/vzdump-qemu-101-2026_11_03-02_14_00.tar", "0", "copie", "alpha", TestName = "not a vm archive")]
    [TestCase("150", "101", "../x:backup/vm/101/2026-11-02T02:12:00Z", "0", "copie", "alpha", TestName = "volume with traversal")]
    [TestCase("150", "101", Vzdump101, "0", "co pie;", "alpha", TestName = "name with forbidden characters")]
    [TestCase("150", "101", Vzdump101, "0", "copie", "al pha", TestName = "pool with forbidden characters")]
    [TestCase("150", "101", Vzdump101, "0", "", "alpha", TestName = "copy without name")]
    [TestCase("101", "101", Vzdump101, "1", "copie", "alpha", TestName = "in place carrying copy fields")]
    [TestCase("150", "101", Vzdump101, "2", "copie", "alpha", TestName = "force neither 0 nor 1")]
    public void Ecriture_WhenRestoreOutsideTheCatalogue_ShouldRefuse(string vmid, string origine, string archive, string force, string nom, string pool) =>
        Assert.That(Ecrire(Restauration(vmid, origine, archive, force, nom, pool)), Is.Null);

    [Test]
    public void Permis_WhenReadingTheConnectorSetting_ShouldAllowRestoreOnlyIfListed()
    {
        var geste = Restauration("150", "101", Vzdump101, "0", "copie", "alpha");

        Assert.Multiple(() =>
        {
            Assert.That(PortailZone.Permis(geste, "demarrer,arreter,redemarrer"), Is.False);
            Assert.That(PortailZone.Permis(geste, "restaurer"), Is.True);
            Assert.That(PortailZone.EstGestePortail(geste), Is.True);
        });
    }

    [Test]
    public void VmDeSauvegarde_WhenVolumes_ShouldReadTheVmNumberStrictly()
    {
        Assert.Multiple(() =>
        {
            Assert.That(CatalogueVm.VmDeSauvegarde(Vzdump101), Is.EqualTo(101));
            Assert.That(CatalogueVm.VmDeSauvegarde(Pbs101), Is.EqualTo(101));
            Assert.That(CatalogueVm.VmDeSauvegarde("local:iso/debian.iso"), Is.Null);
            Assert.That(CatalogueVm.VmDeSauvegarde(Vzdump101 + "\n"), Is.Null);
            Assert.That(CatalogueVm.VmDeSauvegarde(null), Is.Null);
        });
    }
}
