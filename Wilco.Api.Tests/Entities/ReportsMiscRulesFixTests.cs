using Entities.Models;
using Entities.Services;
using Entities.Settings;

namespace Wilco.Api.Tests.Entities;

/// <summary>Reports (1st half), pure rules: Steering over twelve full months, Software (Windows, pre-releases), validated settings, load advice, listening services.</summary>
[TestFixture]
public sealed class ReportsMiscRulesFixTests
{
    [Test]
    public void Roi_ShouldReturnExactlyTwelveFullMonths()
    {
        var today = new DateOnly(2026, 10, 3);
        var history = Enumerable.Range(0, 14).Select(i => new UsageDayDto { Day = new DateOnly(2025, 9, 20).AddMonths(i), Created = 1 }).ToList();
        var hypotheses = new PilotageHypothesesDto { MinutesSavedPerEnvironment = 60, HourlyCost = 10 };

        var months = PilotageCalculator.Roi(history, hypotheses, 0, today).Months;

        Assert.Multiple(() =>
        {
            Assert.That(months, Has.Count.EqualTo(12));
            Assert.That(months[0].Month, Is.EqualTo("2025-11"), "le premier mois affiché est un mois entier, pas un 13e partiel");
            Assert.That(months[^1].Month, Is.EqualTo("2026-10"));
        });
    }

    [Test]
    public void Title_WhenWindows11_ShouldNotRepeatWindows()
    {
        var system = SoftwareCatalog.System(null, "Microsoft Windows 11 Pro", [])!.Value;

        Assert.That($"{system.Known.Name} {system.Version}", Is.EqualTo("Windows 11 Pro"));
    }

    [Test]
    public void Compare_WhenPrerelease_ShouldBeOlder()
    {
        Assert.Multiple(() =>
        {
            Assert.That(SoftwareVersions.Compare("1.0rc1", "1.0"), Is.LessThan(0));
            Assert.That(SoftwareVersions.Compare("3.1.4_rc1", "3.1.4"), Is.LessThan(0));
            Assert.That(SoftwareVersions.Compare("1.0", "1.0rc1"), Is.GreaterThan(0));
            Assert.That(SoftwareVersions.Compare("1.0.1", "1.0rc1"), Is.GreaterThan(0));
            Assert.That(SoftwareVersions.Compare("1.10", "1.9"), Is.GreaterThan(0));
            Assert.That(SoftwareVersions.Compare("1.0", "1.0.0"), Is.Zero);
            Assert.That(SoftwareVersions.Compare("1.0-beta2", "1.0"), Is.LessThan(0));
            Assert.That(SoftwareVersions.Compare("2.0.alpha", "2.0.0"), Is.LessThan(0));
        });
    }

    [Test]
    public void Compare_WhenLettersAreNotPrereleaseWords_ShouldKeepThemNewer()
    {
        Assert.Multiple(() =>
        {
            Assert.That(SoftwareVersions.Compare("1.1.1k", "1.1.1"), Is.GreaterThan(0));
            Assert.That(SoftwareVersions.Compare("1.1.1k", "1.1.1l"), Is.LessThan(0));
            Assert.That(SoftwareVersions.Compare("2.36-9+deb12u4", "2.36-9"), Is.GreaterThan(0));
            Assert.That(SoftwareVersions.Compare("1.2-1ubuntu1", "1.2-1"), Is.GreaterThan(0));
        });
    }

    [TestCase("lun,mar")]
    [TestCase("1-6")]
    [TestCase("0,1")]
    [TestCase("8")]
    [TestCase("")]
    public void WorkDays_WhenAnyItemNotOneToSeven_ShouldBeRefused(string value) =>
        Assert.That(SettingRules.Normalize(ChargeSettings.CapacityWorkDays, value).Error, Is.Not.Null);

    [TestCase("1,2,3,4,5")]
    [TestCase("1, 3 ,7")]
    public void WorkDays_WhenOneToSeven_ShouldBeAccepted(string value) =>
        Assert.That(SettingRules.Normalize(ChargeSettings.CapacityWorkDays, value).Error, Is.Null);

    [TestCase("2/4")]
    [TestCase("a/b/c")]
    [TestCase("0/4/40")]
    [TestCase("")]
    public void MachineSize_WhenNotNnn_ShouldBeRefused(string value)
    {
        Assert.Multiple(() =>
        {
            Assert.That(SettingRules.Normalize(ClientsSettings.MachineSizeS, value).Error, Is.Not.Null);
            Assert.That(SettingRules.Normalize(ClientsSettings.MachineSizeM, value).Error, Is.Not.Null);
            Assert.That(SettingRules.Normalize(ClientsSettings.MachineSizeL, value).Error, Is.Not.Null);
        });
    }

    [Test]
    public void MachineSize_WhenNnn_ShouldBeAccepted() =>
        Assert.That(SettingRules.Normalize(ClientsSettings.MachineSizeS, "2/4/40").Error, Is.Null);

    [TestCase("25:00")]
    [TestCase("abc")]
    [TestCase("")]
    public void BackupTime_WhenNotAClockTime_ShouldBeRefused(string value) =>
        Assert.That(SettingRules.Normalize(ClientsSettings.BackupTime, value).Error, Is.Not.Null);

    [Test]
    public void BackupTime_WhenHhMm_ShouldBeAccepted() =>
        Assert.That(SettingRules.Normalize(ClientsSettings.BackupTime, "02:30").Error, Is.Null);

    [Test]
    public void MaskRestore_WhenNameLooksLikeAlias_ShouldRoundTrip()
    {
        var aliases = new Dictionary<string, string> { ["vm-1"] = "node-1", ["node-1"] = "vm-1" };

        Assert.That(LoadAdviceRules.Restore("vm-1 et node-1", aliases), Is.EqualTo("node-1 et vm-1"));
    }

    [Test]
    public void AiDisabledReason_WhenEnglishAndNoReport_ShouldNotBeFrench()
    {
        using var _ = new CultureScope("en-GB");

        Assert.That(LoadReportDisplay.AiDisabledReason(true, null), Is.EqualTo("Start reading a datacenter first"));
    }

    [Test]
    public void HaSubtitle_WhenEnglish_ShouldUseVMsPlural()
    {
        using var _ = new CultureScope("en-GB");
        MaintenancePreviewDto Preview(int ha) => new()
        {
            Datacenter = new DatacenterRef("dc", "Site", DatacenterProtection.Test), Node = "pve-01",
            Guests = [.. Enumerable.Range(0, ha).Select(i => new MaintenanceGuestDto { VmId = 100 + i, Name = $"vm{i}", Ha = true })]
        };
        string Sub(int ha) => MaintenanceWizardStepRules.StepSub(MaintenanceOperations.HaMaintenance, Preview(ha), MaintenanceOperations.HaMaintenance, MaintenanceRebootMode.Never);

        Assert.Multiple(() =>
        {
            Assert.That(Sub(14), Is.EqualTo("HA · 14 VMs"));
            Assert.That(Sub(1), Is.EqualTo("HA · 1 VM"));
        });
    }

    [Test]
    public void CliCommands_WhenEnglishAndNodeUnknown_ShouldUseEnglishPlaceholder()
    {
        using var _ = new CultureScope("en-GB");

        Assert.That(VmDetailLabelRules.CliCommands(null, null, 7)[3].Item1, Does.Contain("<node>/qemu/7"));
    }

    [Test]
    public void MeasureText_WhenEnglishSwap_ShouldWriteMiB()
    {
        using var en = new CultureScope("en-GB");
        Assert.That(LoadCapacityTopDisplay.MeasureText(512, "MiB"), Is.EqualTo("512 MiB"));
        using var fr = new CultureScope("fr-FR");
        Assert.That(LoadCapacityTopDisplay.MeasureText(512, "MiB"), Is.EqualTo("512 Mio"));
    }

    [Test]
    public void At_WhenAppZoneIsNotParis_ShouldConvertToAppZone()
    {
        using var _ = new CultureScope("fr-FR");
        var tokyo = TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo");
        var instant = new DateTimeOffset(2026, 10, 13, 11, 0, 0, TimeSpan.Zero);

        Assert.Multiple(() =>
        {
            Assert.That(LoadReportDisplay.At(instant, tokyo), Is.EqualTo("13/10 20:00"));
            Assert.That(LoadReportDisplay.Time(instant, tokyo), Is.EqualTo("20:00"));
            Assert.That(LoadReportDisplay.GeneratedAt(instant, tokyo), Is.EqualTo("13/10/2026 à 20:00"));
            Assert.That(LoadReportDisplay.ZoneLabel(tokyo), Does.Contain("Asia/Tokyo"));
        });
    }
}
