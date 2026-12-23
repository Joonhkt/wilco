using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Texts of the MCP reads of the lab: never a VM's password, quotas named like the API.</summary>
[TestFixture]
public sealed class InfraMcpRulesLectLaboTests
{
    [Test]
    public void LaboCredentials_WhenTheVmHasAPassword_ShouldGiveTheAccountAndNeverThePassword()
    {
        var text = InfraMcpRules.LaboCredentials(new LaboCredentialsDto { User = "Administrateur", Password = "hunter2-secret" });

        Assert.Multiple(() =>
        {
            Assert.That(text, Does.Contain("Administrateur"));
            Assert.That(text, Does.Not.Contain("hunter2-secret"));
        });
    }

    /// <summary>The lab reads (pool, last job, capacity) said "Deployed by", "Can retry"…: each returned property has its label, in French and English.</summary>
    [Test]
    public void LaboReads_WhenAPropertyIsDumped_ShouldHaveAFrenchAndAnEnglishLabel()
    {
        var english = Messages.ResourceManager.GetResourceSet(System.Globalization.CultureInfo.GetCultureInfo("en"), true, false);
        var shown = new[] { typeof(JobDto), typeof(JobStepDto), typeof(JobManualActionDto), typeof(LaboCapacityDto), typeof(LaboCapacityNodeDto), typeof(LaboCapacityTemplateDto) }
            .SelectMany(t => t.GetProperties()).Select(p => p.Name).Where(n => n is not ("RequestedById" or "CorrelationId" or "DatacenterId") && !n.EndsWith("Texts", StringComparison.Ordinal))
            .Concat("Configured Pool Datacenter Vms Name VmId Status Node MemTotal EnvironmentName DeployedBy ExpiresAt DeleteAt Mine Shared".Split(' '))
            .Distinct().ToList();

        var missing = shown.Where(n => InfraMcpRules.PropertyLabel(n) is null || english?.GetString("Mcp_Prop_" + n) is not { Length: > 0 }).ToList();

        Assert.That(string.Join(' ', missing), Is.Empty);
    }

    /// <summary>Neither an internal identifier (person, request, datacenter, environment), nor "VM number 0" for someone else's VM.</summary>
    [Test]
    public void LaboJobAndPoolText_WhenInternalIdsExist_ShouldShowNamesAndOmitThem()
    {
        var job = InfraMcpRules.LaboJobText(new JobDto
        {
            Id = "j1", Tool = "lab", Title = "Création", DatacenterId = "dc-secret-id", DatacenterName = "Lyon", RequestedBy = "Ana", RequestedById = "user:5777",
            CorrelationId = "corr-123"
        }, 50);
        var pool = InfraMcpRules.LaboPoolText(new LaboPoolDto
        {
            Configured = true, Pool = "lab", Datacenter = new DatacenterRef("dc-secret-id", "Lyon", DatacenterProtection.Test),
            Vms = [new LaboPoolVmDto { Name = "mine", VmId = 120, EnvironmentId = "env-id", EnvironmentName = "recette" }, new LaboPoolVmDto { Name = "other", VmId = 0, DatacenterId = "dc-secret-id" }]
        }, 50);

        Assert.Multiple(() =>
        {
            Assert.That(job, Does.Contain("Lyon").And.Contain("Ana").And.Not.Contain("user:5777").And.Not.Contain("corr-123").And.Not.Contain("dc-secret-id"));
            Assert.That(pool, Does.Contain("Lyon").And.Contain("recette").And.Contain("120").And.Not.Contain("dc-secret-id").And.Not.Contain("env-id"));
            Assert.That(pool.Split('\n').Single(l => l.Contains("other", StringComparison.Ordinal)), Does.Not.Contain("Vm id"));
        });
    }

    [Test]
    public void LaboLines_WhenEmptyOrOverTheLimit_ShouldSayNoneOrCutAtTheLimit()
    {
        var empty = InfraMcpRules.Describe(Array.Empty<string>(), 10);
        var cut = InfraMcpRules.Describe(new[] { "lab-a-1", "lab-a-2", "lab-a-3" }, 2);

        Assert.Multiple(() =>
        {
            Assert.That(empty, Is.EqualTo(Messages.Mcp_List_Empty));
            Assert.That(cut, Does.Contain("lab-a-1").And.Contain("lab-a-2").And.Not.Contain("lab-a-3"));
            Assert.That(cut, Does.Contain(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Mcp_List_More, 1)));
        });
    }

    [Test]
    public void LaboQuotasWithRoleNames_WhenRolesAreBuiltInOrCustom_ShouldNameThemAndPutTheBuiltInOnesFirst()
    {
        var quotas = new[] { new LaboQuotaDto { Profile = "zeta" }, new LaboQuotaDto { Profile = "Support" }, new LaboQuotaDto { Profile = "DevOps" }, new LaboQuotaDto { Profile = "ghost" } };

        var named = InfraMcpRules.LaboQuotasWithRoleNames(quotas, p => p == "zeta" ? "Alpha" : null, ["DevOps", "Support"]);

        Assert.That(named.Select(q => (q.Profile, q.RoleName)), Is.EqualTo(new[] { ("DevOps", "DevOps"), ("Support", "Support"), ("zeta", "Alpha"), ("ghost", "ghost") }));
    }
}
