extern alias WilcoWeb;

using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Data;
using Wilco.Api.Services;
using LaboUi = WilcoWeb::Wilco.Pages.Labo.LaboUi;

namespace Wilco.Api.Tests.Services;

/// <summary>Lab: calendar days of the deadline, default size, reread that keeps the page, badge of a VM, IPs already taken, reminder
/// mail.</summary>
[TestFixture]
public sealed class LaboPageRulesTests
{
    private static readonly TimeZoneInfo _Plus2 = TimeZoneInfo.CreateCustomTimeZone("plus2", TimeSpan.FromHours(2), "plus2", "plus2");

    [Test]
    public void DaysLeft_WhenTheDeadlineIsLaterTheSameLocalDay_ShouldBeZero()
    {
        var now = new DateTimeOffset(2026, 6, 10, 9, 0, 0, TimeSpan.Zero);
        Assert.Multiple(() =>
        {
            Assert.That(LaboRules.DaysLeft(now, now.AddHours(9), TimeZoneInfo.Utc), Is.Zero, "dernier jour, 18 h : aujourd'hui");
            Assert.That(LaboRules.DaysLeft(now, now.AddHours(16), TimeZoneInfo.Utc), Is.EqualTo(1), "demain 1 h : demain");
            Assert.That(LaboRules.DaysLeft(now, now.AddDays(3).AddHours(5), TimeZoneInfo.Utc), Is.EqualTo(3));
            Assert.That(LaboRules.DaysLeft(now, now.AddMinutes(-1), TimeZoneInfo.Utc), Is.Zero, "échue");
            // 22:30 UTC = 00:30 the next day at +2: the 12 h deadline on that next day is "today" for the person.
            var late = new DateTimeOffset(2026, 6, 10, 22, 30, 0, TimeSpan.Zero);
            Assert.That(LaboRules.DaysLeft(late, new DateTimeOffset(2026, 6, 11, 10, 0, 0, TimeSpan.Zero), _Plus2), Is.Zero);
            Assert.That(LaboRules.DaysLeft(late, new DateTimeOffset(2026, 6, 11, 10, 0, 0, TimeSpan.Zero), TimeZoneInfo.Utc), Is.EqualTo(1));
        });
    }

    [Test]
    public void Expiry_WhenItIsTheLastDay_ShouldSayToday()
    {
        var now = new DateTimeOffset(new DateTime(2026, 6, 10, 9, 0, 0, DateTimeKind.Local));
        var env = new LaboEnvironmentDto { Id = "e", Name = "n", State = LaboState.Ready, ExpiresAt = new DateTimeOffset(new DateTime(2026, 6, 10, 18, 0, 0, DateTimeKind.Local)) };
        using var _ = new CultureScope("fr-FR");
        Assert.That(LaboUi.Expiry(env, now), Is.EqualTo(Messages.Labo_Ui_ExpiresToday));
        Assert.That(LaboUi.ExpiryBadge(env, now), Is.EqualTo(Messages.Labo_Ui_ExpiresToday), "le badge ne dit pas « dans 0 j » ni « dans 1 j »");
        Assert.That(LaboUi.ExpiryBadge(env with { ExpiresAt = env.ExpiresAt.AddDays(2) }, now), Is.EqualTo("expire dans 2 j"));
    }

    [Test]
    public void DaysLeftText_WhenItIsTheLastDay_ShouldSayTodayLikeTheBadgeNotZeroDays()
    {
        var now = new DateTimeOffset(new DateTime(2026, 6, 10, 9, 0, 0, DateTimeKind.Local));
        var env = new LaboEnvironmentDto { Id = "e", Name = "n", State = LaboState.Ready, ExpiresAt = new DateTimeOffset(new DateTime(2026, 6, 10, 18, 0, 0, DateTimeKind.Local)) };
        using var _ = new CultureScope("fr-FR");
        Assert.Multiple(() =>
        {
            Assert.That(LaboUi.DaysLeftText(env, now), Is.EqualTo(LaboUi.ExpiryBadge(env, now)).And.Not.Contain("0 jour"));
            Assert.That(LaboUi.DaysLeftText(env with { ExpiresAt = env.ExpiresAt.AddDays(1) }, now), Is.EqualTo(Messages.Labo_Ui_Day));
            Assert.That(LaboUi.DaysLeftText(env with { ExpiresAt = env.ExpiresAt.AddDays(12) }, now), Is.EqualTo(LaboUi.Days(12)));
        });
        using var en = new CultureScope("en-US");
        Assert.That(LaboUi.DaysLeftText(env, now), Is.EqualTo("expires today"));
    }

    [Test]
    public void DefaultSize_WhenMediumBustsTheClusterCeilings_ShouldTakeTheLargestThatFits()
    {
        var capacity = new LaboCapacityDto
        {
            ClusterRamMaxPercent = 85, NodeRamMaxPercent = 90,
            Nodes =
            [
                new LaboCapacityNodeDto { Name = "pve-01", Online = true, MemUsedMb = 40 * 1024, MemTotalMb = 64 * 1024 },
                new LaboCapacityNodeDto { Name = "pve-02", Online = true, MemUsedMb = 40 * 1024, MemTotalMb = 64 * 1024 }
            ],
            Templates = [new LaboCapacityTemplateDto { VmId = 9001, Name = "tpl", Node = "pve-01", MemoryMb = 2048, SharedStorage = true }]
        };
        LaboSizeDto[] sizes = [new(LaboSize.Small, "S", 1, 2 * 1024), new(LaboSize.Medium, "M", 2, 40 * 1024), new(LaboSize.Large, "L", 4, 60 * 1024)];
        var quota = new LaboQuotaDto { MaxMemoryMb = 1024 * 1024 };

        var size = LaboHome.DefaultSize(sizes, quota, 0, mb => LaboCapacity.FitsAtMemory(capacity, 9001, mb));

        Assert.Multiple(() =>
        {
            Assert.That(LaboCapacity.FitsAtMemory(capacity, 9001, 2 * 1024), Is.True);
            Assert.That(LaboCapacity.FitsAtMemory(capacity, 9001, 40 * 1024), Is.False);
            Assert.That(size, Is.EqualTo(LaboSize.Small));
            Assert.That(LaboHome.DefaultSize(sizes, quota, 0, _ => true), Is.EqualTo(LaboSize.Medium), "tout tient : M");
        });
    }

    [Test]
    public void KeepsEnvironmentOnError_WhenTheReadFailsOnTheNetwork_ShouldKeepTheSheet()
    {
        Assert.Multiple(() =>
        {
            Assert.That(LaboRules.KeepsEnvironmentOnError(ApiErrorCodes.TransportError), Is.True);
            Assert.That(LaboRules.KeepsEnvironmentOnError(ApiErrorCodes.InternalError), Is.True);
            Assert.That(LaboRules.KeepsEnvironmentOnError(ApiErrorCodes.NotFound), Is.False);
            Assert.That(LaboRules.KeepsEnvironmentOnError(ApiErrorCodes.Forbidden), Is.False);
        });
    }

    [Test]
    public void StatusDot_WhenTheVmIsAbsentOrUnknown_ShouldNotLookLikeACreation()
    {
        Assert.Multiple(() =>
        {
            Assert.That(LaboUi.StatusDot(LaboRules.AbsentVmStatus), Is.EqualTo("status-stopped"));
            Assert.That(LaboUi.StatusDot(GuestStatuses.Unknown), Is.EqualTo("status-stopped"));
            Assert.That(LaboUi.StatusDot(GuestStatuses.Paused), Is.EqualTo("status-stopped"));
            Assert.That(LaboUi.StatusDot(GuestStatuses.Suspended), Is.EqualTo("status-stopped"));
            Assert.That(LaboUi.StatusDot(GuestStatuses.Running), Is.EqualTo("status-running"));
        });
        using var _ = new CultureScope("fr-FR");
        Assert.Multiple(() =>
        {
            Assert.That(LaboUi.StatusLabel(LaboRules.AbsentVmStatus), Is.EqualTo("absente"));
            Assert.That(LaboUi.StatusLabel(GuestStatuses.Running), Is.EqualTo("en marche"));
            Assert.That(LaboUi.StatusLabel(GuestStatuses.Paused), Is.EqualTo("arrêtée"));
            Assert.That(LaboUi.StatusLabel(GuestStatuses.Unknown), Is.EqualTo("inconnue"));
        });
    }

    [Test]
    public void FreeOctets_WhenNewVmJustTookTheNumberOfAnAddress_ShouldSkipIt()
    {
        var vnet = new NewVmVnetDto { Name = "vnet20", Tag = 20, Prefix = "10.0.120", Gateway = 254, PrefixLength = 24 };
        var taken = new HashSet<int> { NewVmRules.VmIdFromIp("10.0.120.50")!.Value };

        var free = LaboIpRules.FreeOctets(vnet, new VmIpRange(50, 60), 151, 199, new HashSet<string>(), 3, taken);

        Assert.That(free, Is.EqualTo(new[] { 51, 52, 53 }));
    }

    [Test]
    public void Reminder_WhenTheOwnerReadsEnglish_ShouldNotContainAFrenchWord()
    {
        var env = new LaboEnvironmentRow { Id = "e1", Name = "demo", OwnerId = "u1", DatacenterId = "dc1", ModelName = "model", ExpiresAt = DateTimeOffset.UtcNow.AddDays(2) };
        var settings = new LaboSettingsDto { MaxExtensions = 3, ExtensionDays = 7 };
        using (new CultureScope("en-GB"))
        {
            var many = LaboService.Reminder(LaboReminder.BeforeExpiry, env, settings).Body;
            env.Extensions = 2;
            var one = LaboService.Reminder(LaboReminder.BeforeExpiry, env, settings).Body;
            Assert.Multiple(() =>
            {
                Assert.That(many, Does.Not.Contain("prolongation"));
                Assert.That(many, Does.Contain("3 extensions"));
                Assert.That(one, Does.Contain("1 extension ").Or.Contain("1 extension of"));
            });
        }

        using (new CultureScope("fr-FR"))
        {
            env.Extensions = 0;
            Assert.That(LaboService.Reminder(LaboReminder.BeforeExpiry, env, settings).Body, Does.Contain("3 prolongations"));
            env.Extensions = 2;
            Assert.That(LaboService.Reminder(LaboReminder.BeforeExpiry, env, settings).Body, Does.Contain("1 prolongation "));
        }
    }
}
