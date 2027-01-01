using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class OtherWilcoRulesTests
{
    private const string Typed = "typed@pve!t";

    [TestCase("wilco@pve", "", "x", "wilco@pve")]
    [TestCase("wilco-2@pam", "", "x", "wilco-2@pam")]
    [TestCase("wilco-9@pve", "", "x", "wilco-9@pve")]
    [TestCase("ops-ete@pve", "", "x", "ops-ete@pve")]
    [TestCase("wilco-provision@pve", "", "provision", "wilco-provision@pve")]
    [TestCase("robot@pve", "Another name jeton-auto", "x", "robot@pve")]
    [TestCase("robot@pve", " wilco ", "x", "robot@pve")]
    [TestCase("local~ana@wilco", "7", "auto", "@wilco")]
    [TestCase("root@pam", "", "wilco", "root@pam!wilco")]
    [TestCase("root@pam", "admin of wilco", "backup", null)]
    [TestCase("wilcox@pve", "", "x", null)]
    [TestCase("wilco-1@pve", "", "x", null)]
    [TestCase("wilco-10@pve", "", "x", null)]
    [TestCase("robot@pve", null, "x", null)]
    public void Watched_WhenAnAccountHasANameOrAMarkOfWilco_ShouldKeepIt(string id, string? comment, string token, string? expected)
    {
        var watched = OtherWilcoRules.Watched([new PveUser { UserId = id, Comment = comment, Tokens = [new PveUserToken(token)] }], Typed,
            ["wilco", "Ops Été", "ops-ete"]);

        Assert.That(watched, Is.EquivalentTo(expected is null ? [Typed] : new[] { Typed, expected }), "the token just typed always counts");
    }

    // Proxmox looks for the text anywhere in the account.
    [TestCase("wilco@pve!any", "wilco@pve", true)]
    [TestCase("ana@wilco!auto", "@wilco", true)]
    [TestCase("root@pam!wilco", "root@pam!wilco", true)]
    [TestCase("mywilco@pve", "wilco@pve", false)]
    [TestCase("wilco@pve2", "wilco@pve", false)]
    [TestCase("ana@wilco-ldap", "@wilco", false)]
    [TestCase("root@pam", "root@pam!wilco", false)]
    [TestCase("root@pam!wilco2", "root@pam!wilco", false)]
    public void IsBy_WhenTheFilterOfProxmoxFindsMore_ShouldKeepTheAccountOnly(string user, string watched, bool expected) =>
        Assert.That(OtherWilcoRules.IsBy(user, watched), Is.EqualTo(expected));

    [Test]
    public void LastAct_WhenATaskStillRuns_ShouldBeNow()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(100);

        Assert.Multiple(() =>
        {
            Assert.That(OtherWilcoRules.LastAct([], now), Is.Null);
            Assert.That(OtherWilcoRules.LastAct([("a", 20), ("b", 50), ("c", 30)], now), Is.EqualTo(new ProxmoxAct("b", DateTimeOffset.FromUnixTimeSeconds(50))));
            Assert.That(OtherWilcoRules.LastAct([("b", 90), ("c", null)], now), Is.EqualTo(new ProxmoxAct("c", now)));
        });
    }
}
