using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;
using Wilco.Connecteur.Proxmox;
using Wilco.Connecteur.Zone;
using Wilco.Contrats;

namespace Wilco.Api.Tests.Proxmox;

/// <summary>
///     Arming is specific to the key and to the user: it is separated in all three
///     directions. An armed person does not make their tokens write; the approval of token A does not apply to token B; the arming of a token
///     does not apply to the person in the interface.
/// </summary>
[TestFixture]
public sealed class ArmementJetonSeparationTests
{
    private const string Alice = "alice";

    private static readonly AppUser _Person = new(Alice, "alice@example.com", [], null, null);
    private static readonly AppUser _TokenA = _Person with { TokenId = 7 };
    private static readonly AppUser _TokenB = _Person with { TokenId = 8 };

    private ArmingService _Arming = null!;
    private ITokenArmingGrants _Grants = null!;
    private ArmementCoeur _Veto = null!;
    private readonly DatacenterRecord _Prod = TestData.Datacenter("dc-prod");

    [SetUp]
    public void SetUp()
    {
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(SecuritySettings.ArmingMinutes).Returns(30);
        _Arming = new ArmingService(TimeProvider.System, settings);
        _Grants = Substitute.For<ITokenArmingGrants>();
        var datacenters = Substitute.For<IDatacenterRepository>();
        datacenters.GetAsync("dc-prod", Arg.Any<CancellationToken>()).Returns(_Prod);
        _Veto = new ArmementCoeur(_Arming, _Grants, datacenters, Substitute.For<IPbsServerRepository>(), null);
    }

    [Test]
    public async Task VerifierAsync_WhenThePersonIsArmed_ShouldRefuseHerToken()
    {
        _Arming.Arm(_Person.ArmingId, _Prod);

        Assert.Multiple(async () =>
        {
            Assert.That((await VerifierAsync(_TokenA))?.Code, Is.EqualTo(CodesVeto.NonArme), "le jeton n'a pas d'accord à lui");
            Assert.That(await VerifierAsync(_Person), Is.Null, "la personne écrit dans l'interface");
        });
    }

    [Test]
    public async Task VerifierAsync_WhenTokenAHasAGrant_ShouldRefuseTokenB()
    {
        _Grants.AllowsAsync(Arg.Is<AppUser>(u => u.TokenId == 7), _Prod, Arg.Any<ProxmoxWrite>(), Arg.Any<CancellationToken>()).Returns(true);

        Assert.Multiple(async () =>
        {
            Assert.That(await VerifierAsync(_TokenA), Is.Null, "accord du jeton A");
            Assert.That((await VerifierAsync(_TokenB))?.Code, Is.EqualTo(CodesVeto.NonArme), "le jeton B n'en profite pas");
        });
    }

    [Test]
    public async Task VerifierAsync_WhenTokenAHoldsAToolGrant_ShouldRefuseTokenBAndThePerson()
    {
        using (_Arming.EnterToolGrant(_TokenA.ArmingId, _Prod, DateTimeOffset.UtcNow.AddMinutes(15)))
        {
            var tokenA = await VerifierAsync(_TokenA);
            var tokenB = await VerifierAsync(_TokenB);
            var person = await VerifierAsync(_Person);

            Assert.Multiple(() =>
            {
                Assert.That(tokenA, Is.Null, "accord de l'outil MCP du jeton A");
                Assert.That(tokenB?.Code, Is.EqualTo(CodesVeto.NonArme));
                Assert.That(person?.Code, Is.EqualTo(CodesVeto.NonArme), "l'armement d'un jeton n'arme pas la personne");
            });
        }
    }

    [Test]
    public void HoldForJob_WhenThePersonIsArmedAndHerTokenLaunchesAJob_ShouldNotHoldIt()
    {
        _Arming.Arm(_Person.ArmingId, _Prod);

        _Arming.HoldForJob("job-1", _TokenA.ArmingId, _Prod);

        Assert.That(_Arming.JobArmedUntil("job-1", _TokenA.ArmingId, _Prod), Is.Null);
    }

    [Test]
    public void ArmingId_WhenATokenCalls_ShouldDifferFromThePersonAndFromHerOtherTokens() =>
        Assert.Multiple(() =>
        {
            Assert.That(_Person.ArmingId, Is.EqualTo(Alice));
            Assert.That(_TokenA.ArmingId, Is.Not.EqualTo(_Person.ArmingId).And.Not.EqualTo(_TokenB.ArmingId));
        });

    private async Task<RefusArmement?> VerifierAsync(AppUser user)
    {
        using var portee = _Veto.Ouvrir(user, _Prod);
        var now = DateTimeOffset.UtcNow;
        var ordre = new Ordre(VersionsContrat.Courante, NumeroOrdre.Nouveau(), now, now.AddSeconds(30), "local", "dc-prod",
            new Emetteur(user.Id, user.Email, NatureEmetteur.Personne, null, null), portee.Id, new Geste(GestesVeto.Armement, []));
        return await _Veto.VerifierAsync(ordre, new ProxmoxWrite(HttpMethod.Post, "/nodes/pve1/qemu/104/status/reboot", null), CancellationToken.None);
    }
}
