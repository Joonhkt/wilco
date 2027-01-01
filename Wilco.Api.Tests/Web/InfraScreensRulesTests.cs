extern alias WilcoWeb;

using Entities.Models;
using Entities.Services;
using WilcoWeb::Wilco.Services;

namespace Wilco.Api.Tests.Web;

/// <summary>Small rules behind the rights, keys and sign-out screens.</summary>
[TestFixture]
public sealed class InfraScreensRulesTests
{
    [Test]
    public void Perimeter_WhenAGroupIsNotDescribed_ShouldStayNarrowedAndShowItsIdentifier()
    {
        var token = new ApiTokenDto { Name = "ci", Perimeter = ["g1", "g2"], PerimeterGroups = [new ApiTokenPerimeterGroupDto("g1", "Labo", false)] };

        Assert.Multiple(() =>
        {
            Assert.That(ApiTokenPerimeterRules.IsNarrowed(token), Is.True);
            Assert.That(ApiTokenPerimeterRules.Shown(token).Select(g => g.Name), Is.EqualTo(new[] { "Labo", "g2" }));
            Assert.That(ApiTokenPerimeterRules.IsNarrowed(new ApiTokenDto { Name = "ci" }), Is.False);
        });
    }

    [Test]
    public void KeyRights_WhenALineLeavesWriteEverything_ShouldKeepTheOthersOnly()
    {
        var domains = ApiTokenScopes.Domains.Where(d => !ApiTokenScopes.IsExplicit(d)).ToList();
        var (changed, other) = (domains[0], domains[1]);
        var all = new HashSet<string> { ApiTokenScopes.WriteAll };

        var result = ApiTokenRightsEdit.With(all, changed, 0, [.. domains.SelectMany(d => new[] { $"{d}:r", $"{d}:w" })]);

        Assert.Multiple(() =>
        {
            Assert.That(ApiTokenRightsEdit.Has(all, changed, true), Is.True, "« tout écrire » se voit sur chaque ligne");
            Assert.That(result, Does.Not.Contain(ApiTokenScopes.WriteAll));
            Assert.That(ApiTokenRightsEdit.Has(result, changed, false), Is.False);
            Assert.That(ApiTokenRightsEdit.Has(result, other, true), Is.True);
        });
    }

    [Test]
    public void KeyRights_WhenThePersonCannotGiveADomain_ShouldNotNameIt()
    {
        var domains = ApiTokenScopes.Domains.Where(d => !ApiTokenScopes.IsExplicit(d)).ToList();

        var result = ApiTokenRightsEdit.With(new HashSet<string> { ApiTokenScopes.ReadAll }, domains[0], 1, [$"{domains[0]}:r", $"{domains[1]}:r"]);

        Assert.That(result, Is.EquivalentTo(new[] { $"{domains[0]}:r", $"{domains[1]}:r" }));
    }

    [Test]
    public void AnswersFromAddress_WhenItWouldAcceptAnAccessRequest_ShouldOnlyHighlight()
    {
        Assert.Multiple(() =>
        {
            Assert.That(AccessRequestRules.AnswersFromAddress(AdminGesture.GroupArrival, "accept"), Is.False);
            Assert.That(AccessRequestRules.AnswersFromAddress(AdminGesture.GroupArrival, "refuse"), Is.True);
            Assert.That(AccessRequestRules.AnswersFromAddress(AdminGesture.RoleGrant, "accept"), Is.True);
            Assert.That(AccessRequestRules.AnswersFromAddress(AdminGesture.RoleGrant, null), Is.False);
        });
    }

    [Test]
    public void AdminChange_WhenSomeoneLosesAndSomeoneGetsTheAdmin_ShouldNameBoth()
    {
        var both = RightsLabelRules.AdminChange(new AdminRevocationDto { LoserNames = "Alice", GainerNames = "Bruno" }, "Chloé");
        var gain = RightsLabelRules.AdminChange(new AdminRevocationDto { GainerNames = "Bruno" }, "Chloé");

        Assert.Multiple(() =>
        {
            Assert.That(both, Does.Contain("Alice").And.Contain("Bruno"));
            Assert.That(gain, Does.Contain("Bruno").And.Not.Contain("perd"));
        });
    }

    [Test]
    public void WithLogin_WhenTheDisplayedNameIsChosenByTheAccount_ShouldAddTheLogin()
    {
        var user = new UserDto { Id = "7", Login = "alice", DisplayName = "Bruno Roux" };

        Assert.Multiple(() =>
        {
            Assert.That(RightsListRules.WithLogin(user), Is.EqualTo("Bruno Roux (alice)"));
            Assert.That(RightsListRules.WithLogin([user], "user:7", "Bruno Roux"), Is.EqualTo("Bruno Roux (alice)"));
            Assert.That(RightsListRules.WithLogin([user], "group:7", "Support"), Is.EqualTo("Support"));
        });
    }

    [Test]
    public async Task FinishAsync_WhenAPageStillHasWork_ShouldRunItOnceForThisPersonOnly()
    {
        var relays = new OpenRelays();
        var (mine, other, done) = (0, 0, 0);
        relays.BeforeSignOut("a", () => { mine++; return Task.CompletedTask; });
        relays.BeforeSignOut("b", () => { other++; return Task.CompletedTask; });
        relays.BeforeSignOut("a", () => { done++; return Task.CompletedTask; }).Dispose();

        await relays.FinishAsync("a", TimeSpan.FromSeconds(10));
        await relays.FinishAsync("a", TimeSpan.FromSeconds(10));

        Assert.That((mine, other, done), Is.EqualTo((1, 0, 0)));
    }

    [Test]
    public async Task FinishAsync_WhenTheWorkFailsOrHangs_ShouldNotHoldTheSignOut()
    {
        var relays = new OpenRelays();
        relays.BeforeSignOut("a", () => throw new InvalidOperationException("API injoignable"));
        relays.BeforeSignOut("b", () => new TaskCompletionSource().Task);

        await relays.FinishAsync("a", TimeSpan.FromSeconds(10));
        var finishing = relays.FinishAsync("b", TimeSpan.FromMilliseconds(50));

        Assert.That(await Task.WhenAny(finishing, Task.Delay(TimeSpan.FromSeconds(20))), Is.SameAs(finishing));
    }
}
