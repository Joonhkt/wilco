using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Pure rules on values written by someone else (a VM, a management card, an archive, a stored text): never an unexpected exception, a
///     secret shown, nor an unknown state taken for a healthy one.
/// </summary>
[TestFixture]
public sealed class UntrustedInputRulesTests
{
    [TestCase("TrueNAS 99999999999.1")]
    [TestCase("TrueNAS SCALE 99999999999.1")]
    [TestCase("pfSense 2.99999999999")]
    public void Detect_WhenTheVersionNumberIsTooLong_ShouldNotReadIt(string text) =>
        Assert.That(OsAppliances.Detect(text), Is.Null);

    [Test]
    public void MaskSecrets_WhenTheSecretIsNestedOrWrittenTwice_ShouldMaskItEverywhere()
    {
        HashSet<string> names = new(StringComparer.OrdinalIgnoreCase) { "password" };
        const string nested = """{"host":"web","db":{"password":"one"},"users":[{"Password":["two"]},{"name":"bob"}],"password":"three","password":"four"}""";

        var masked = ClientOperationRules.MaskSecrets(nested, names);

        Assert.That(masked, Does.Contain("web").And.Contain("bob"));
        foreach (var secret in new[] { "one", "two", "three", "four" })
            Assert.That(masked, Does.Not.Contain(secret));
    }

    [Test]
    public void MaskSecrets_WhenTheTextCannotBeRead_ShouldMaskAllOfIt() =>
        Assert.That(ClientOperationRules.MaskSecrets("{\"password\":\"clear\"", new HashSet<string> { "password" }), Is.EqualTo(ClientOperationRules.Masked));

    [Test]
    public void MassPreviewId_WhenTheNumberNowBelongsToAnotherVm_ShouldChange() =>
        Assert.That(InfraMcpRules.MassPreviewId("bulk_guests_power", "dc1", [new McpMassItem("web-02", 101, "running")]),
            Is.Not.EqualTo(InfraMcpRules.MassPreviewId("bulk_guests_power", "dc1", [new McpMassItem("web-01", 101, "running")])));

    [Test]
    public void HealthFixName_WhenTheListOfTheFixChanges_ShouldNotBeCoveredByTheSameApproval()
    {
        static string Name(string shown) => TokenArmingRules.HealthFixName("Paris", "pve1", "Purger",
            InfraMcpRules.HealthFixSeen(new HealthFixDto { Check = "snapshot-old", Cause = "x", Gesture = "Purger", Shown = shown }));
        var longList = string.Join(',', Enumerable.Range(100, 80).Select(i => $"{i}:before-upgrade"));

        Assert.Multiple(() =>
        {
            Assert.That(Name("101:a,102:b"), Is.Not.EqualTo(Name("101:a,102:b,103:c")));
            Assert.That(Name(longList), Is.Not.EqualTo(Name(longList + ",999:x")));
            Assert.That(Name(longList), Has.Length.LessThanOrEqualTo(256).And.Contain("Paris : pve1 → Purger"));
            Assert.That(TokenArmingRules.IsHealthFixName(Name(longList)), Is.True);
        });
    }

    [Test]
    public void IsHttpsUrl_WhenTheHostHoldsATypographicQuote_ShouldRefuseIt()
    {
        const string url = "https://example.com‘;calc;‘/setup.msi";
        const string host = "https://exam’ple.com/setup.msi";
        Assert.Multiple(() =>
        {
            Assert.That(WindowsUnattend.IsHttpsUrl(url), Is.False);
            Assert.That(WindowsUnattend.IsHttpsUrl(host), Is.False);
            Assert.That(WindowsUnattend.IsHttpsUrl("https://example.com/setup.msi"), Is.True);
        });
    }

    [TestCase("password: |\n  hunter2\n  hunter3\nhostname: web", "hostname: web")]
    [TestCase("chpasswd:\n  list: |\n    root:hunter2\n    ops:hunter3\n  expire: False\nhostname: web", "  expire: False\nhostname: web")]
    [TestCase("chpasswd:\n  list:\n  - root:hunter2\n  users:\n  - {name: ops, password: hunter3}\nhostname: web", "hostname: web")]
    [TestCase("users:\n  - {name: ops, passwd: hunter2, lock_passwd: false}\nhostname: web", "hostname: web")]
    [TestCase("users:\n  - name: ops\n    \"passwd\": hunter2\nhostname: web", "  - name: ops")]
    [TestCase("chpasswd: {list: \"root:hunter2\", expire: False}\nhostname: web", "hostname: web")]
    [TestCase("hostname: web\npassword: \"hunter2\nhunter3\"\nuser: ops", "hostname: web")]
    public void MaskSecrets_WhenThePasswordSpansABlockAListOrAnInlineMap_ShouldHideAllOfIt(string text, string kept)
    {
        var masked = CloudInitRules.MaskSecrets(text);
        Assert.That(masked, Does.Not.Contain("hunter").And.Contain(kept).And.Contain("*****"));
    }

    [Test]
    public void MaskSecrets_WhenNothingIsSecret_ShouldLeaveTheTextAsIs()
    {
        const string text = "#cloud-config\nusers:\n  - name: ops\n    lock_passwd: true\n    sudo: ALL=(ALL) NOPASSWD:ALL\nchpasswd:\n  expire: False\n";
        Assert.That(CloudInitRules.MaskSecrets(text), Is.EqualTo(text));
    }

    [TestCase("/redfish/v1/%2e%2e/%2e%2e/admin")]
    [TestCase("/redfish/v1/%2E%2e/admin")]
    [TestCase("/redfish/v1/.%2e/admin")]
    [TestCase("/redfish/v1/%252e%252e/admin")]
    public void Resolve_WhenTheLinkClimbsOutOfTheServiceOnceDecoded_ShouldRefuseIt(string path) =>
        Assert.That(NodeHardwareRules.Resolve(new Uri("https://10.0.0.5/redfish/v1"), path), Is.Null);

    [TestCase("7")]
    [TestCase("1")]
    [TestCase("On, Off")]
    public void PowerOf_WhenTheStateIsNotAName_ShouldBeUnknown(string state) =>
        Assert.That(NodeHardwareRules.PowerOf(state), Is.EqualTo(HostPowerState.Unknown));

    [Test]
    public void IsCatalogueAction_WhenAFragmentFollows_ShouldLookAtThePathOnly()
    {
        var action = NodeHardwareRules.CatalogueActions.First();
        Assert.That(NodeHardwareRules.IsCatalogueAction($"/redfish/v1/Systems/1/Actions/Other#/Actions/{action}"), Is.False);
    }

    [Test]
    public void IsKey_WhenAnotherCurveOrBytesAfterTheKey_ShouldRefuse()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var other = ECDsa.Create(ECCurve.NamedCurves.brainpoolP256r1);
        Assert.Multiple(() =>
        {
            Assert.That(NodeScriptSigning.IsKey(NodeScriptSigning.PublicKey(key)), Is.True);
            Assert.That(NodeScriptSigning.IsKey(NodeScriptSigning.PublicKey(other)), Is.False);
            Assert.That(NodeScriptSigning.IsKey(Convert.ToBase64String([.. key.ExportSubjectPublicKeyInfo(), 1, 2, 3])), Is.False);
        });
    }

    /// <summary>Archive of one file whose zip64 field gives another size and another position than its own.</summary>
    private static byte[] Zip64Entry(long size, long packed, long offset)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, true))
        {
            using var entry = archive.CreateEntry("theme.json").Open();
            entry.Write("{}"u8);
        }

        var zip = stream.ToArray();
        var end = zip[^22..];
        var start = (int)BinaryPrimitives.ReadUInt32LittleEndian(end.AsSpan(16));
        var directory = zip[start..^22];
        directory.AsSpan(20, 8).Fill(0xFF);
        directory.AsSpan(42, 4).Fill(0xFF);
        BinaryPrimitives.WriteUInt16LittleEndian(directory.AsSpan(30), 28);
        var extra = new byte[28];
        extra[0] = 1;
        extra[2] = 24;
        BinaryPrimitives.WriteInt64LittleEndian(extra.AsSpan(4), size);
        BinaryPrimitives.WriteInt64LittleEndian(extra.AsSpan(12), packed);
        BinaryPrimitives.WriteInt64LittleEndian(extra.AsSpan(20), offset);
        BinaryPrimitives.WriteUInt32LittleEndian(end.AsSpan(12), (uint)(directory.Length + extra.Length));
        return [.. zip[..start], .. directory, .. extra, .. end];
    }

    [TestCase(2, 4, -5)]
    [TestCase(-2, 4, 0)]
    [TestCase(2, -4, 0)]
    [TestCase(2, 4, long.MinValue)]
    [TestCase(2, long.MaxValue, 0)]
    [TestCase(2, 4, long.MaxValue)]
    public void Read_WhenAFileOfTheArchiveHasAnImpossiblePosition_ShouldRefuseIt(long size, long packed, long offset)
    {
        ThemeReading? reading = null;
        Assert.That(() => reading = ThemePackage.Read(Zip64Entry(size, packed, offset), 1024 * 1024), Throws.Nothing);
        Assert.That(reading!.Error, Is.EqualTo(Messages.Theme_Error_NotZip));
    }

    [Test]
    public void InEachLanguage_WhenFirstReadInTheOtherLanguage_ShouldStillTakeTheMostSpecificTemplate()
    {
        var french = string.Format(System.Globalization.CultureInfo.InvariantCulture, Messages.ResourceManager.GetString(nameof(Messages.Maintenance_Title), Languages.CultureOf("fr"))!, "zz-first-read", "xx");
        using var english = new CultureScope("en");

        var texts = ResourceTexts.InEachLanguage(french);

        Assert.That(texts?["en"], Is.EqualTo(string.Format(System.Globalization.CultureInfo.InvariantCulture, Messages.ResourceManager.GetString(nameof(Messages.Maintenance_Title), Languages.CultureOf("en"))!, "zz-first-read", "xx")));
    }

    [Test]
    public void Names_WhenTheDevicePathIsEmpty_ShouldMatchNothing()
    {
        Assert.Multiple(() =>
        {
            Assert.That(DiskFixRules.Names("12873465928374659283", "", null), Is.False);
            Assert.That(DiskFixRules.Names("12873465928374659283", "/dev/", null), Is.False);
            Assert.That(DiskFixRules.Names("-part1", "", "/dev/disk/by-id/"), Is.False);
            Assert.That(DiskFixRules.Names("sdb3", "/dev/sdb", null), Is.True);
        });
    }

    [Test]
    public void Job_WhenAStepOnlyTargetsOrMentionsAHiddenVm_ShouldDropItsNumberEverywhere()
    {
        var mask = GuestMask.Of([(102, "secret-db")]);
        var manual = new JobManualActionDto { Instruction = "Arrêter secret-db", Command = "qm stop 102" };
        var job = new JobDto
        {
            Id = "j", Tool = "t", Title = "T", DatacenterId = "dc1", DatacenterName = "dc1", RequestedBy = "x", Origin = "/datacenters/dc1/vms/102",
            Steps =
            [
                new JobStepDto { Index = 0, Label = "Migrer", Guest = new GuestTarget { DatacenterId = "dc1", VmId = 102 }, Upid = "UPID:pve1:1::qmigrate:102:", Manual = manual },
                new JobStepDto { Index = 1, Label = "Migrer", Message = "secret-db est restée", Upid = "UPID:pve1:2::qmigrate:102:", HasOutput = true },
                new JobStepDto { Index = 2, Label = "Migrer web (103)", Guest = new GuestTarget { DatacenterId = "dc1", VmId = 103 }, Upid = "UPID:pve1:3::qmigrate:103:" }
            ]
        };

        var seen = MaintenanceProjection.Job(job, mask);

        Assert.Multiple(() =>
        {
            Assert.That(System.Text.Json.JsonSerializer.Serialize(seen), Does.Not.Contain("102"));
            Assert.That((seen.Steps[2].Guest?.VmId, seen.Steps[2].Upid), Is.EqualTo((103, "UPID:pve1:3::qmigrate:103:")));
            Assert.That(MaintenanceProjection.Job(job with { Origin = "/datacenters/dc1/vms/103" }, mask).Origin, Is.EqualTo("/datacenters/dc1/vms/103"));
        });
    }

    [Test]
    public void Status_WhenTheQuorumCannotBeRead_ShouldNotSayThatEverythingRestarts()
    {
        var report = new CapacityReportDto
        {
            Datacenter = new DatacenterRef("dc1", "dc1", DatacenterProtection.Test), Verdict = NodeLossVerdict.Absorbed,
            Quorum = new QuorumDto { Nodes = 2, OnlineNodes = 2, QDevice = QDeviceState.Unknown }, Nodes = [new NodeCapacityDto { Node = "a", Online = true }]
        };
        Assert.Multiple(() =>
        {
            Assert.That(PraView.Status(report, []), Is.Not.EqualTo(PraStatus.AllRestart));
            Assert.That(PraView.ToTreat(report, []), Is.True);
            Assert.That(ReportHistoryRules.CapacityCounters(report), Does.Not.ContainKey("survives"));
            Assert.That(ReportHistoryRules.CapacityCounters(report with { Verdict = NodeLossVerdict.Partial })["survives"], Is.Zero, "a VM would stay stopped, whatever the quorum");
        });
    }

    [TestCase("::1%1")]
    [TestCase("::%1")]
    [TestCase("fe80::1%3")]
    public void IsPrivate_WhenTheAddressCarriesAScope_ShouldIgnoreIt(string address) => Assert.That(GuestIpRules.IsPrivate(address), Is.True);

    [TestCase("9999_12_31-23_59_59")]
    [TestCase("0001_01_01-00_00_00")]
    public void LifeStart_WhenTheArchiveHasAnImpossibleDate_ShouldNotThrow(string at)
    {
        var row = new GuestCreationRow(1, AuditActions.Restore, "u", "dc1", "101", $"archive=local:backup/vzdump-qemu-101-{at}.vma.zst; nouvelle machine=101; nom=web") { At = DateTimeOffset.UnixEpoch.AddYears(50) };
        Assert.That(() => GuestCreationRules.LifeStart([row], 101, []), Throws.Nothing);
    }

    [TestCase("\"out-data\" : \"\\ud83d\"")]
    [TestCase("\"out-data\" : \"x\", \"exited\" : 1.5")]
    public void Parse_WhenTheAgentAnswersAnUnreadableValue_ShouldSayUnreadable(string field)
    {
        var reads = GuestListenParser.Parse("guest=211\ntype=linux\n{\n\"exitcode\" : 0,\n" + field + "\n}\nguest-end=211\n");
        Assert.That(reads.Single().Failure, Is.EqualTo(GuestListenFailure.Unreadable));
    }

    [TestCase("a.")]
    [TestCase("a-")]
    [TestCase("a+")]
    [TestCase("--a")]
    [TestCase("pve-")]
    public void Redact_WhenTheTextRepeatsAPattern_ShouldStayFast(string pattern)
    {
        // Large enough for a search that starts again at each character to last a minute, on any machine.
        var text = string.Concat(Enumerable.Repeat(pattern, 2_000_000 / pattern.Length));
        var watch = Stopwatch.StartNew();

        AiExplainRules.Redact(text);

        Assert.That(watch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(15)));
    }

    [Test]
    public void Redact_WhenAnAddressFollowsALongWord_ShouldStillHideIt()
    {
        var shown = AiExplainRules.Redact("see " + new string('a', 200) + "http://intranet/x and custom+scheme.v1://intranet/y");
        Assert.That(shown, Does.Not.Contain("intranet"));
    }

    [Test]
    public void DiskPlacementRefusal_WhenTheTotalExceedsAnInteger_ShouldStillRefuse()
    {
        var storage = new NewVmStorageDto { Storage = "ceph", Total = 1L << 40 };
        Assert.Multiple(() =>
        {
            Assert.That(NewVmRules.DiskPlacementRefusal(storage, [("ceph", 605)], 1_100_000_000), Is.Not.Null);
            Assert.That(NewVmRules.DiskPlacementRefusal(storage, [("ceph", int.MaxValue), ("ceph", 10)]), Is.Not.Null);
            Assert.That(NewVmRules.DiskGbByStorage("ceph", int.MaxValue, [new NewVmDiskRequest("ceph", 10)])["ceph"], Is.EqualTo(int.MaxValue));
        });
    }

    [Test]
    public void MissingFunction_WhenARebalancingIsScheduled_ShouldAskTheToolsToo()
    {
        AccessGrant Grant(string function) => new(function, ScopeType.Datacenter, "dc1", "dc1");
        string? Missing(params AccessGrant[] grants) => ActionPlannerScope.MissingFunction(f => AccessScope.Of(grants, f), "dc1", [101],
            [new ActionStepDto { Kind = ActionStepKind.ClusterRebalance }], new Dictionary<int, string?> { [101] = null });
        Assert.Multiple(() =>
        {
            Assert.That(Missing(Grant(Capabilities.VmMigrate)), Is.EqualTo(Capabilities.Tools));
            Assert.That(Missing(Grant(Capabilities.VmMigrate), Grant(Capabilities.Tools)), Is.Null);
        });
    }
}
