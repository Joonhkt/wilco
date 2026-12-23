using System.Text.Json.Serialization;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Texts of the MCP reads of storage, Ceph and PBS: facts, cut lists, never a secret.</summary>
[TestFixture]
public sealed class InfraMcpRulesLectVmStockageTests
{
    private sealed record Item(string Name, long UsedBytes);

    private sealed record Sample
    {
        public string Server { get; init; } = "";
        public string Password { get; init; } = "";
        public string ApiSecret { get; init; } = "";
        [JsonIgnore]
        public string Hidden { get; init; } = "";
        public bool Installed { get; init; }
        public int PgsTotal { get; init; }
        public DateOnly Date { get; init; }
        public string? Empty { get; init; }
        public IReadOnlyList<Item> Items { get; init; } = [];
    }

    [Test]
    public void Describe_WhenTheObjectCarriesSecretsAndHiddenFields_ShouldNeverShowThem()
    {
        var text = InfraMcpRules.Describe(new Sample { Server = "pbs1", Password = "hunter2", ApiSecret = "s3cr3t", Hidden = "cache", Installed = true, PgsTotal = 128, Date = new DateOnly(2026, 11, 1) }, 10);

        Assert.Multiple(() =>
        {
            // A date alone reads as a date, never field by field.
            Assert.That(text, Does.Contain(new DateOnly(2026, 11, 1).ToString("d", System.Globalization.CultureInfo.CurrentCulture)).And.Not.Contain("739920"));
            Assert.That(text, Does.Contain("pbs1").And.Contain("128").And.Contain(Messages.Mcp_Prop_PgsTotal).And.Contain(Messages.Mcp_Lect_Yes));
            Assert.That(text, Does.Not.Contain("hunter2").And.Not.Contain("s3cr3t").And.Not.Contain("cache").And.Not.Contain("Empty"));
        });
    }

    [Test]
    public void Describe_WhenAListIsEmptyOrOverTheLimit_ShouldSayNoneOrCutAtTheLimit()
    {
        var items = new[] { new Item("a", 1024), new Item("b", 2048), new Item("c", 4096) };

        var empty = InfraMcpRules.Describe(Array.Empty<Item>(), 10);
        var cut = InfraMcpRules.Describe(new Sample { Server = "x", Items = items }, 2);

        Assert.Multiple(() =>
        {
            Assert.That(empty, Is.EqualTo(Messages.Mcp_List_Empty));
            Assert.That(cut, Does.Contain(Words.Labeled(Messages.Mcp_Prop_Items + " (3)", "").TrimEnd()).And.Contain("- " + Words.Labeled(Messages.Mcp_Prop_Name, "a"))
                .And.Contain("- " + Words.Labeled(Messages.Mcp_Prop_Name, "b")).And.Not.Contain(Words.Labeled(Messages.Mcp_Prop_Name, "c")));
            Assert.That(cut, Does.Contain(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Mcp_List_More, 1)));
            Assert.That(cut, Does.Contain(DisplayFormat.Bytes(1024)), "une taille en octets se lit en unités");
        });
    }

    [Test]
    public void ParseRelocationNics_WhenTheCardHasNoAddress_ShouldProposeOneAndWhenUnreadableShouldSayWhy()
    {
        var ok = InfraMcpRules.ParseRelocationNics(["101, net0, vmbr1, 10.0.0.5", "102 net1 vmbr2"], out var none);
        var bad = InfraMcpRules.ParseRelocationNics(["net0 vmbr1"], out var problem);

        Assert.Multiple(() =>
        {
            Assert.That(none, Is.Null);
            Assert.That(ok.Select(c => (c.VmId, c.Key, c.Network, c.Ip, c.Propose)),
                Is.EqualTo(new[] { (101, "net0", "vmbr1", (string?)"10.0.0.5", false), (102, "net1", "vmbr2", null, true) }));
            Assert.That(bad, Is.Empty);
            Assert.That(problem, Does.Contain("net0 vmbr1"));
        });
    }

    [Test]
    public void ParseRelocationVmIds_WhenAutoTypedOrUnreadable_ShouldProposeKeepTheNumberOrSayWhy()
    {
        var ok = InfraMcpRules.ParseRelocationVmIds(["101:2101", "102:AUTO"], out var none);
        InfraMcpRules.ParseRelocationVmIds(["101:abc"], out var problem);

        Assert.Multiple(() =>
        {
            Assert.That(none, Is.Null);
            Assert.That(ok.Select(c => (c.VmId, c.TargetVmId, c.Propose)), Is.EqualTo(new[] { (101, (int?)2101, false), (102, null, true) }));
            Assert.That(problem, Does.Contain("101:abc"));
        });
    }
}
