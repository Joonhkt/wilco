using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class IdentityBlockRulesTests
{
    private static IdentityAccountDto Account(string person, string state, bool assumed = false) => new() { Person = person, State = state, Assumed = assumed };

    // Block figures: the ready and to-renew ones count as people; assumed ones apart; a departure does not count.
    [Test]
    public void Counts_WhenAccountsHaveEveryState_ShouldCountPeopleAssumedAndPendingApart()
    {
        IdentityAccountDto[] accounts =
        [
            Account("a", "ready"), Account("b", "renew"), Account("c", "create"), Account("d", "removed"), Account("wilco-systeme", "ready", assumed: true)
        ];

        Assert.Multiple(() =>
        {
            Assert.That(IdentityBlockRules.Counts(accounts), Is.EqualTo((People: 2, Assumed: 1, Pending: 2)));
            Assert.That(IdentityBlockRules.Progress(accounts), Is.EqualTo((Done: 2, Total: 3)));
            Assert.That(IdentityBlockRules.Ordered(accounts).Select(a => a.Person), Is.EqualTo(new[] { "b", "c", "a", "d", "wilco-systeme" }));
            Assert.That(IdentityBlockRules.RenewalDays(90), Is.EqualTo(15));
            Assert.That(IdentityBlockRules.RenewalDays(3), Is.EqualTo(1));
        });
    }

    // After "Stop only": only the accounts still there are shown, with the last token end date.
    [Test]
    public void Kept_WhenSomeAccountsAreAlreadyRemoved_ShouldKeepTheOthersAndGiveTheLastTokenEnd()
    {
        var early = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
        var late = early.AddDays(19);
        IdentityAccountDto[] accounts = [Account("a", "ready") with { TokenEnd = early }, Account("b", "renew") with { TokenEnd = late }, Account("c", "removed") with { TokenEnd = late.AddDays(30) }];

        Assert.Multiple(() =>
        {
            Assert.That(IdentityBlockRules.Kept(accounts).Select(a => a.Person), Is.EqualTo(new[] { "a", "b" }));
            Assert.That(IdentityBlockRules.LastTokenEnd(IdentityBlockRules.Kept(accounts)), Is.EqualTo(late));
            Assert.That(IdentityBlockRules.LastTokenEnd([Account("d", "create")]), Is.Null, "pas de jeton : pas de date");
        });
    }
}
