using Entities.Constants;
using Entities.Models;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Portail;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;
using Wilco.Connecteur.Zone;
using Wilco.Contrats;

namespace Wilco.Api.Tests.Portail;

/// <summary>Processing of the requests sent up: each action of the batch has its outcome, even when another throws an unexpected exception.</summary>
[TestFixture]
public sealed class CoeurSyncPanneTests
{
    private static readonly DateTimeOffset _Maintenant = new(2026, 11, 2, 12, 0, 0, TimeSpan.Zero);
    private static readonly IdentifiantsOpaques _Ids = new(new byte[32]);

    private sealed class HorlogeFixe(DateTimeOffset maintenant) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => maintenant;
    }

    // The action took place: a later audit failure does not make it a failure for the client.
    [Test]
    public async Task Execute_WhenAuditFailsAfterASuccessfulGesture_ShouldStillReportSuccess()
    {
        var datacenter = TestData.Datacenter();
        var inventaire = Substitute.For<IInventoryService>();
        inventaire.FindFreshGuestAsync("dc1", 101, Arg.Any<CancellationToken>()).Returns(new GuestContext(datacenter, new GuestSummary
        {
            DatacenterId = "dc1", VmId = 101, DatacenterName = "Prod 1", Name = "web-01", Node = "pve-2", Status = GuestStatuses.Running, Type = GuestType.Qemu
        }));
        var clients = Substitute.For<IProxmoxClientFactory>();
        var audit = Substitute.For<IAuditService>();
        audit.LogAsync(Arg.Any<AppUser>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<AuditContext?>())
            .Returns(_ => Task.FromResult<string?>(null), _ => throw new InvalidOperationException("audit indisponible"));
        var executeur = new ExecuteurGestesPortail(inventaire, clients, audit, NullLogger<ExecuteurGestesPortail>.Instance);
        var demande = new DemandePortail(Guid.NewGuid().ToString("D"), "alpha", _Ids.Pour("dc1", 101), GestePortail.Arreter, "jean@alpha", _Maintenant);

        var refus = await executeur.ExecuterAsync(demande, new CibleClient("alpha", "dc1", 101), new Geste(GestesVm.Arreter, [new ChampFormulaire(GestesVm.VmId, "101")]),
            CancellationToken.None);

        Assert.That(refus, Is.Null);
        await clients.Received(1).GesteVmAsync(Arg.Any<DatacenterRecord>(), Arg.Any<AppUser>(), Arg.Any<Geste>(), Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task Sync_WhenSecondGestureThrows_ShouldAnswerFailure()
    {
        var (_, carte) = VuesPortail.Construire([new ClientPortail(VuesPortailTests.Client("alpha"), [VuesPortailTests.Vm(101, "alpha"), VuesPortailTests.Vm(102, "alpha")])],
            _Ids, _Maintenant);
        var permis = JugeDemandes.Permis("demarrer,arreter,redemarrer");
        var premiere = new DemandePortail(Guid.NewGuid().ToString("D"), "alpha", _Ids.Pour("dc1", 101), GestePortail.Arreter, "jean@alpha", _Maintenant);
        var seconde = new DemandePortail(Guid.NewGuid().ToString("D"), "alpha", _Ids.Pour("dc1", 102), GestePortail.Arreter, "jean@alpha", _Maintenant);
        var executeur = Substitute.For<IExecuteurGestesPortail>();
        executeur.ExecuterAsync(Arg.Is<DemandePortail>(d => d.Id == premiere.Id), Arg.Any<CibleClient>(), Arg.Any<Geste>(), Arg.Any<CancellationToken>())
            .Returns((string?)null);
        executeur.ExecuterAsync(Arg.Is<DemandePortail>(d => d.Id == seconde.Id), Arg.Any<CibleClient>(), Arg.Any<Geste>(), Arg.Any<CancellationToken>())
            .Returns<Task<string?>>(_ => throw new InvalidOperationException("imprévu"));
        var coeur = new CoeurSync(executeur, new HorlogeFixe(_Maintenant), NullLogger<CoeurSync>.Instance);
        var demandes = new DemandesPortail([premiere, seconde]);

        var issues = await coeur.TraiterAsync(demandes, carte, permis, TimeSpan.FromMinutes(10), CancellationToken.None);
        var rejouees = await coeur.TraiterAsync(demandes, carte, permis, TimeSpan.FromMinutes(10), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(issues.Issues, Is.EquivalentTo(new[]
            {
                new IssueDemande(premiere.Id, StatutDemande.Acceptee, null), new IssueDemande(seconde.Id, StatutDemande.Refusee, CodesDemande.Echec),
            }), "le geste déjà fait est rapporté, l'autre est dit en échec");
            Assert.That(rejouees.Issues, Is.EquivalentTo(issues.Issues), "même issue au tour suivant");
        });
        await executeur.Received(1).ExecuterAsync(Arg.Is<DemandePortail>(d => d.Id == seconde.Id), Arg.Any<CibleClient>(), Arg.Any<Geste>(), Arg.Any<CancellationToken>());
    }
}
