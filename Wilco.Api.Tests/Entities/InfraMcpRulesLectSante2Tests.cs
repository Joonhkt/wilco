using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Texts of the MCP reads of the report email, reports and vulnerabilities: scan launched, "Installed" filters, report read without a secret.</summary>
[TestFixture]
public sealed class InfraMcpRulesLectSante2Tests
{
    [Test]
    public void VulnerabilityScanStarted_WhenTheScanStarts_ShouldNameTheCountTheJobAndTheToolToFollowIt()
    {
        var text = InfraMcpRules.VulnerabilityScanStarted(new VulnerabilityScanStartDto { Count = 12, JobId = "j-7" });

        Assert.That(text, Does.Contain("12").And.Contain("j-7").And.Contain("get_job"));
    }

    [Test]
    public void InstalledFilter_WhenEmptyOrOverTheCaps_ShouldDropBlanksAndCutAtFiftyValuesOfAHundredCharacters()
    {
        var values = Enumerable.Range(0, 60).Select(i => i == 3 ? "  " : new string('x', i == 5 ? 150 : 10)).ToList();

        var kept = InfraMcpRules.InstalledFilter(values);

        Assert.Multiple(() =>
        {
            Assert.That(InfraMcpRules.InstalledFilter(null), Is.Empty);
            Assert.That(kept, Has.Length.EqualTo(50));
            Assert.That(kept, Has.None.Matches<string>(string.IsNullOrWhiteSpace));
            Assert.That(kept.Max(v => v.Length), Is.EqualTo(100));
        });
    }

    [Test]
    public void ReportLines_WhenTheListIsEmptyOrOverTheLimit_ShouldSayNoneOrCutAtTheLimit()
    {
        var mutes = Enumerable.Range(1, 3).Select(i => new VulnerabilityMuteDto { Id = i, Value = "CVE-2026-" + i, Reason = "raison " + i }).ToList();

        var cut = InfraMcpRules.Describe(mutes, 2);

        Assert.Multiple(() =>
        {
            Assert.That(InfraMcpRules.Describe(Array.Empty<VulnerabilityMuteDto>(), 10), Is.EqualTo(Messages.Mcp_List_Empty));
            Assert.That(cut, Does.Contain("CVE-2026-1").And.Contain("CVE-2026-2").And.Not.Contain("CVE-2026-3"));
            Assert.That(cut, Does.Contain(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Mcp_List_More, 1)));
        });
    }
}
