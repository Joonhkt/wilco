using System.Diagnostics;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Validation;

namespace Wilco.Api.Tests.Entities;

/// <summary>Pure rules of the Datacenters and node pages: version of an export, ring, QDevice script, Proxmox messages, "Coming up", pool, time without date.</summary>
[TestFixture]
[SetCulture("fr-FR")]
public sealed class DatacenterNodeDefectsTests
{
    [TestCase("1.0.0-beta.3", "1.0.0-beta.2", ConfigurationVersionStatus.Newer)]
    [TestCase("1.0.0", "1.0.0-beta.2", ConfigurationVersionStatus.Newer)]
    [TestCase("1.0.0-beta.2", "1.0.0", ConfigurationVersionStatus.Older)]
    [TestCase("1.0.0-beta.10", "1.0.0-beta.9", ConfigurationVersionStatus.Newer)]
    [TestCase("1.0.0-beta.2", "1.0.0-beta.2", ConfigurationVersionStatus.Same)]
    [TestCase("1.0.0-beta.2+abc", "1.0.0-beta.2", ConfigurationVersionStatus.Same)]
    [TestCase("1.0.0-alpha.9", "1.0.0-beta.2", ConfigurationVersionStatus.Older)]
    public void CompareVersion_WhenPackageIsNewerPreRelease_ShouldBeNewer(string file, string app, ConfigurationVersionStatus expected) =>
        Assert.That(ConfigurationImportRules.CompareVersion(file, app), Is.EqualTo(expected));

    [Test]
    public void Whole_WhenTwelvePointFive_ShouldBeThirteen()
    {
        var ring = DatacenterSheetRules.Ring(0.125, 0.125);
        Assert.That(ring.Value, Is.EqualTo("13"));
    }

    [Test]
    public void QnetdInstall_WhenAuthorizedKeysHasNoTrailingNewline_ShouldNotGlueKeys()
    {
        var dir = Directory.CreateTempSubdirectory("qdevice-keys").FullName;
        try
        {
            var file = Path.Combine(dir, "authorized_keys");
            File.WriteAllText(file, "ssh-ed25519 AAAAexisting user@host");
            // The fragment of the "qnetd-install" case that writes the keys, directed to a temporary folder.
            var script = NodeSshRules.QDeviceHostCommands.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("@MARK@", NodeSshRules.QDeviceKeyMark, StringComparison.Ordinal);
            var start = script.IndexOf("mkdir -p /root/.ssh", StringComparison.Ordinal);
            var end = script.IndexOf("echo keys=added", StringComparison.Ordinal);
            var fragment = script[start..end].Replace("/root/.ssh", dir, StringComparison.Ordinal);
            var arg = "ssh-ed25519:AAAAnewkey";
            using var process = Process.Start(new ProcessStartInfo("bash", ["-c", $"set -f; arg='{arg}'; qn_ifs=$IFS\n{fragment}"]) { RedirectStandardError = true })!;
            process.WaitForExit();

            var lines = File.ReadAllLines(file);
            Assert.That(lines, Is.EqualTo(new[] { "ssh-ed25519 AAAAexisting user@host", $"ssh-ed25519 AAAAnewkey {NodeSshRules.QDeviceKeyMark}" }));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [TestCase("Cluster not running", "La VM est déjà arrêtée")]
    [TestCase("service 'pvedaemon' is not running", "La VM est déjà arrêtée")]
    [TestCase("pvestatd not running", "La VM est déjà arrêtée")]
    public void Explain_WhenServiceNotRunning_ShouldNotSayVmStopped(string raw, string forbidden) =>
        Assert.That(ProxmoxErrorRules.Explain(raw)?.Sentence ?? "", Does.Not.Contain(forbidden));

    [TestCase("VM 100 not running")]
    [TestCase("CT 100 not running")]
    [TestCase("unable to connect to VM 100 qmp socket - timeout; VM 100 not running")]
    public void Explain_WhenVmNotRunning_ShouldSayVmStopped(string raw) =>
        Assert.That(ProxmoxErrorRules.Explain(raw)?.Sentence, Does.Contain("déjà arrêtée"));

    private static readonly TimeSpan _Offset = TimeSpan.FromHours(2);
    private static readonly DateTimeOffset _Now = new(2026, 10, 17, 20, 8, 0, _Offset);

    [Test]
    public void Describe_WhenRunAtPassedAndDeferred_ShouldNotSayIn1Minute()
    {
        var text = UpcomingRules.In(_Now.AddHours(-3), _Now);
        Assert.That(text, Does.Not.Contain("dans 1 min").And.Not.Contain("dans 0"));
        Assert.That(text, Is.EqualTo(Messages.Upcoming_Retry));
    }

    [Test]
    public void PoolId_WhenStartsWithDigit_ShouldAccept()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ProxmoxValidator.PoolId("2024-clients"), Is.Null);
            Assert.That(ProxmoxValidator.PoolId("_infra"), Is.Null);
            Assert.That(ProxmoxValidator.PoolId("prod.web-1"), Is.Null);
            Assert.That(ProxmoxValidator.PoolId("avec espace"), Is.Not.Null);
            Assert.That(ProxmoxValidator.PoolId("."), Is.Not.Null, "« . » et « .. » sortiraient de l'URL pools/{id}");
            Assert.That(ProxmoxValidator.PoolId(".."), Is.Not.Null);
            Assert.That(ProxmoxValidator.PoolId("..x"), Is.Null);
            Assert.That(ProxmoxValidator.PoolId(new string('a', 41)), Is.Not.Null);
        });
    }

    [Test]
    public void BackupJob_WhenPoolStartsWithDigit_ShouldNotRefuseThePool()
    {
        var request = new BackupJobRequest { Selection = BackupSelection.Pool, Pool = "2024-clients", Id = "nuit", Storage = "pbs-demo", Schedule = "21:00" };
        Assert.That(ProxmoxValidator.BackupJob(request, true), Is.Not.EqualTo(Messages.Validation_BackupSelection));
    }

    [Test]
    public void TimeOrDate_WhenYesterday_ShouldIncludeTheDate()
    {
        var now = new DateTimeOffset(2026, 10, 17, 20, 8, 0, TimeSpan.Zero);
        var local = TimeZoneInfo.Local;
        var today = new DateTimeOffset(TimeZoneInfo.ConvertTime(now, local).Date.AddHours(9), TimeZoneInfo.ConvertTime(now, local).Offset);
        Assert.Multiple(() =>
        {
            Assert.That(DisplayFormat.TimeOrDate(today, today.AddHours(2)), Is.EqualTo("09:00"));
            Assert.That(DisplayFormat.TimeOrDate(today.AddDays(-1), today.AddHours(2)), Does.Match(@"^\d\d/\d\d 09:00$"));
        });
    }
}
