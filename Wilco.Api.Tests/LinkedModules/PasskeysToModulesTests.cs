using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.LinkedModules;
using Wilco.Connecteur.Zone.Passkeys;
using Wilco.Contrats.Modules;
using static Wilco.Api.Tests.LinkedModules.ModuleHouse;

namespace Wilco.Api.Tests.LinkedModules;

/// <summary>Passkeys of the core told to the modules (section 8 of the contract of the core), against a module that keeps its list.</summary>
[TestFixture]
public sealed class PasskeysToModulesTests
{
    private static readonly PasskeyConnue _Ann = new("a2V5LTE", "ann", "Blue\nkey", [251, 239, 190], [1, 2], 0, true, EtatPasskey.Active, Start, null, false, "ann@example.com");
    private static readonly PasskeyConnue _Bob = _Ann with { Id = "a2V5LTI", Oid = "bob", Nom = "", Upn = null, Admin = false };

    private static ShownPasskey Shown(PasskeyConnue passkey) =>
        new(passkey.Id, passkey.Oid, passkey.Nom, passkey.Admin, Digests.OfPasskey(passkey.Id, passkey.ClePublique, passkey.Oid, passkey.Admin));

    private static readonly ShownPasskey _Gone = Shown(_Bob with { Id = "Z29uZQ" });

    /// <summary>One pass of the core over a module that shows <paramref name="passkeys" />. Gives the orders that it received.</summary>
    private static async Task<IReadOnlyList<Order>> PassAsync(ShownPasskeys? passkeys, params PasskeyConnue[] ours)
    {
        var (house, far, session) = await ReadyAsync(Protection.Production);
        using var _ = house;
        far.OnHealth = () => house.Hub.ToldHealth(session, new AllHealth(new Dictionary<string, Health>(), ProofBy.Core, passkeys));
        var store = Substitute.For<IStockPasskeys>();
        store.ListerAsync(Arg.Any<CancellationToken>()).Returns(ours);
        using var service = new PasskeysToModules(new ModuleLinks(null!, house.Hub), store, Substitute.For<IVerificateurPasskey>(), house.Time, NullLogger<PasskeysToModules>.Instance);

        var pass = service.PassOnAsync(CancellationToken.None);
        var orders = new List<Order>();
        while (!pass.IsCompleted)
        {
            if (far.Received == orders.Count)
            {
                await Task.WhenAny(pass, Task.Delay(5));
                continue;
            }

            orders.Add(await far.OrderAsync(orders.Count + 1));
            house.Hub.Answered(session, orders[^1].Number, Done("{}"));
        }

        await pass;
        return orders;
    }

    [Test]
    public async Task PassOnAsync_WhenAPasskeyIsNotKnownThere_ShouldAnnounceThemAll()
    {
        var pending = _Bob with { Id = "cGVuZGluZw", Etat = EtatPasskey.EnAttente };
        var simulated = _Bob with { Id = "c2ltdQ", Simulee = true };

        var orders = await PassAsync(new ShownPasskeys(false, [Shown(_Ann)], []), _Ann, _Bob, pending, simulated);

        Assert.That(orders, Has.Count.EqualTo(1));
        Assert.Multiple(() =>
        {
            Assert.That((orders[0].Function, orders[0].Module, orders[0].Place, orders[0].Version, orders[0].Proof), Is.EqualTo((ModuleContract.AnnouncePasskeys, "dns", "dns", 1, (Proof?)null)));
            Assert.That(orders[0].By, Is.EqualTo(new By("wilco", "wilco", null, null)));
            Assert.That(orders[0].Arguments["passkeys"].EnumerateArray().Select(p => string.Join(' ', p.EnumerateObject().Select(f => $"{f.Name}={f.Value}"))), Is.EqualTo(new[]
            {
                "id=a2V5LTE person=ann personName=ann@example.com name=Bluekey admin=True publicKey=++++ userHandle=AQI=",
                "id=a2V5LTI person=bob personName=bob name=passkey admin=False publicKey=++++ userHandle=AQI="
            }));
        });
    }

    [Test]
    public async Task PassOnAsync_WhenOnlyWaitingThere_ShouldNotAnnounceItAgain() =>
        Assert.That(await PassAsync(new ShownPasskeys(false, [Shown(_Ann)], [Shown(_Bob)]), _Ann, _Bob), Is.Empty);

    [Test]
    public async Task PassOnAsync_WhenTheRightOfAnAdministratorChanged_ShouldAnnounceItAgain() =>
        Assert.That((await PassAsync(new ShownPasskeys(false, [Shown(_Ann), Shown(_Bob with { Admin = true })], []), _Ann, _Bob)).Select(o => o.Function),
            Is.EqualTo(new[] { ModuleContract.AnnouncePasskeys }));

    [Test]
    public async Task PassOnAsync_WhenAPasskeyIsGoneFromTheCore_ShouldTakeItAwayThere()
    {
        var orders = await PassAsync(new ShownPasskeys(false, [Shown(_Ann), _Gone], []), _Ann);

        Assert.That(orders.Select(o => $"{o.Function} {o.Arguments["id"]}"), Is.EqualTo(new[] { $"{ModuleContract.RemovePasskey} {_Gone.Id}" }));
    }

    [Test]
    public async Task PassOnAsync_WhenTheCoreHasNoAdministratorLeft_ShouldTakeNothingAway()
    {
        Assert.That(await PassAsync(new ShownPasskeys(false, [Shown(_Ann), Shown(_Bob)], []), _Bob), Is.Empty);
        Assert.That(await PassAsync(new ShownPasskeys(false, [Shown(_Ann)], [])), Is.Empty);
    }

    [Test]
    public async Task PassOnAsync_WhenAFileDecidesOrNothingIsSaid_ShouldTellNothing()
    {
        Assert.That(await PassAsync(new ShownPasskeys(true, [_Gone], []), _Ann), Is.Empty);
        Assert.That(await PassAsync(null, _Ann), Is.Empty);
    }

    [Test]
    public async Task ToldHealth_WhenAFingerprintIsNone_ShouldNotShowIt()
    {
        var (house, _, session) = await ReadyAsync(Protection.Test);
        using var _ = house;

        house.Hub.ToldHealth(session, new AllHealth(new Dictionary<string, Health>(), ProofBy.Core, new ShownPasskeys(false, [], [_Gone with { Fingerprint = "$(reboot)" }, Shown(_Ann)])));

        Assert.That((await house.DnsAsync()).Passkeys!.Waiting.Select(p => $"{p.Id} {p.Name}"), Is.EqualTo(new[] { "a2V5LTE Bluekey" }));
    }
}
