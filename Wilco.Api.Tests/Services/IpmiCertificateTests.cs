using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>IPMI certificate: fingerprint, handshake decision, "Accept the new certificate" action.</summary>
[TestFixture]
public sealed class IpmiCertificateTests
{
    private const string Old = "E0:90:DA:E9:B1:95:AC:44:D7:D2:71:2B:11:F9:5D:2A:07:3C:87:36:00:67:18:7B:AC:F6:EA:DD:5B:42:09:A0";
    private const string New = "EC:08:02:A4:01:D3:C6:A4:C8:29:51:72:F8:7A:9E:05:98:F3:A1:3D:41:6C:A9:C9:B1:24:0C:73:F8:1E:81:B5";

    private static readonly AppUser Admin = new("u1", "admin@x", [UserRoles.DevOps], null, null);
    private static readonly AppUser Operator = new("u2", "op@x", [UserRoles.IT], null, null);
    private static readonly DatacenterRecord Dc = new() { Id = "dc1", Name = "Paris", ApiUrl = "https://pve:8006", TokenId = "t@pve!x", TokenSecret = "s" };

    [TestCase("ipmi-certificate", AuditActions.NodeIpmiCertificate)]
    [TestCase("host-repo-none", AuditActions.NodeSetup)]
    public void SignatureOf_WhenAFixIsConfirmed_ShouldSignItsAction(string check, string action) =>
        Assert.That(HealthFixSignature.Of(new HealthFixDto { Check = check, Cause = "", Gesture = "" }, null).Gestures,
            Does.Contain(PasskeyPlan.ForAudit(action).Gestures[0]));

    [Test]
    public void Fingerprint_WhenHashed_ShouldBeSha256InColonSeparatedUppercaseHex()
    {
        var value = IpmiCertificateRules.Fingerprint("abc"u8);

        Assert.That(value, Has.Length.EqualTo(95));
        Assert.That(value, Does.StartWith("BA:78:16:BF"));
    }

    [TestCase(null, Old, true, false, true, TestName = "Accepts_WhenNoPinAndTrusted_ShouldAccept")]
    [TestCase(null, Old, false, true, true, TestName = "Accepts_WhenNoPinAndInternalAllowed_ShouldAccept")]
    [TestCase(null, Old, false, false, false, TestName = "Accepts_WhenNoPinAndInternalRefused_ShouldRefuse")]
    [TestCase(Old, Old, false, true, true, TestName = "Accepts_WhenPinMatches_ShouldAccept")]
    [TestCase(Old, New, true, true, false, TestName = "Accepts_WhenPinDiffers_ShouldRefuseEvenIfTrusted")]
    [TestCase(Old, null, true, true, false, TestName = "Accepts_WhenPinAndNoCertificate_ShouldRefuse")]
    public void Accepts_Cases(string? pinned, string? presented, bool trusted, bool internalAllowed, bool expected) =>
        Assert.That(IpmiCertificateRules.Accepts(pinned, presented, trusted, internalAllowed), Is.EqualTo(expected));

    [Test]
    public void Same_WhenCaseOrSeparatorsDiffer_ShouldMatch() =>
        Assert.That(IpmiCertificateRules.Same(Old, Old.Replace(":", "", StringComparison.Ordinal).ToLowerInvariant()), Is.True);

    [Test]
    public void Changed_WhenNoPin_ShouldBeFalse() =>
        Assert.That(IpmiCertificateRules.Changed(null, New), Is.False);

    [Test]
    public void Lines_WhenFullFingerprint_ShouldGiveTwoLinesOf16Bytes() =>
        Assert.That(IpmiCertificateRules.Lines(Old), Is.EqualTo(new[] { Old[..47], Old[48..] }));

    [Test]
    public void OctetLines_WhenOneOctetDiffers_ShouldMarkOnlyThatOctetOnTwoLines()
    {
        var other = Old.Replace("E0:90", "E0:91", StringComparison.Ordinal);

        var lines = IpmiCertificateRules.OctetLines(Old, other);

        Assert.That(lines, Has.Count.EqualTo(2));
        Assert.That(lines.Sum(l => l.Count), Is.EqualTo(32));
        Assert.That(lines.SelectMany(l => l).Where(o => o.Differs).Select(o => o.Text), Is.EqualTo(new[] { "90" }));
    }

    [Test]
    public void OctetLines_WhenSameIgnoringCase_ShouldMarkNothing() =>
        Assert.That(IpmiCertificateRules.OctetLines(Old, Old.ToLowerInvariant()).SelectMany(l => l), Has.None.Property("Differs").True);

    private static (IpmiCertificateAcceptFix Fix, FakeIpmiCertificates Store, IProxmoxClientFactory Clients) Fix()
    {
        var datacenters = Substitute.For<IDatacenterRepository>();
        datacenters.GetAsync("dc1", Arg.Any<CancellationToken>()).Returns(Dc);
        var store = new FakeIpmiCertificates();
        var clients = Substitute.For<IProxmoxClientFactory>();
        clients.EnsureArmedAsync(Dc, Arg.Any<AppUser>(), Arg.Any<OperationCode?>(), Arg.Any<CancellationToken>()).Returns(_ => { store.Calls.Add("arm"); return Task.CompletedTask; });
        return (new IpmiCertificateAcceptFix(datacenters, clients, store), store, clients);
    }

    private static HealthFixContext Context(AppUser user, string node = "pve2", string? shown = New) =>
        new(user, "dc1", new HealthFindingDto { Category = "c", Title = "t", Detail = "d", Check = HealthCheckIds.IpmiCertificate, Subject = node }, Shown: shown);

    [Test]
    public async Task DiagnoseAsync_WhenRefusedCertificateNoted_ShouldShowThePresentedFingerprint() =>
        Assert.That((await Fix().Fix.DiagnoseAsync(Context(Admin), CancellationToken.None)).Shown, Is.EqualTo(New));

    [Test]
    public async Task ApplyAsync_WhenPresentedFingerprintChangedSinceTheWindowOpened_ShouldRefuseWithoutAccepting()
    {
        var (fix, store, _) = Fix();
        const string seen = "AA:08:02:A4:01:D3:C6:A4:C8:29:51:72:F8:7A:9E:05:98:F3:A1:3D:41:6C:A9:C9:B1:24:0C:73:F8:1E:81:B5";

        var refused = await Assert.ThrowsAsync<ApiException>(() => fix.ApplyAsync(Context(Admin, shown: seen), CancellationToken.None));
        Assert.That(refused!.StatusCode, Is.EqualTo(409));
        Assert.That(() => fix.ApplyAsync(Context(Admin, shown: null), CancellationToken.None), Throws.InstanceOf<ApiException>());
        Assert.That(store.Calls, Has.None.StartsWith("accept"));
    }

    [TestCase(true, false, true)]
    [TestCase(false, true, true)]
    [TestCase(false, false, false)]
    public void NotesChange_WhenOtherCertificatePresented_ShouldNoteForRegisteredReadsAndTheHealthProbeButNotTest(bool remember, bool noteChange, bool expected) =>
        Assert.That(IpmiCertificateRules.NotesChange(remember, noteChange), Is.EqualTo(expected));

    [TestCase("AA:BB", "aa:bb", true, true)]
    [TestCase("AA:BB", "AA:CC", true, false)]
    [TestCase("AA:BB", "AA:BB", false, false)]
    [TestCase(null, "AA:BB", true, false)]
    [TestCase("AA:BB", null, true, false)]
    public void ClearsPresented_WhenPinnedCertificateReadAgain_ShouldClearOnlyForARegisteredIpmi(string? pinned, string? presented, bool remember, bool expected) =>
        Assert.That(IpmiCertificateRules.ClearsPresented(pinned, presented, remember), Is.EqualTo(expected));

    [Test]
    public async Task DiagnoseAsync_WhenAdminInfra_ShouldShowBothFingerprintsWithoutBlocker()
    {
        var diagnosis = await Fix().Fix.DiagnoseAsync(Context(Admin), CancellationToken.None);

        Assert.That(diagnosis.Comparisons, Has.Count.EqualTo(2));
        Assert.That(diagnosis.Comparisons![0], Has.Property("Value").EqualTo(Old).And.Property("Against").EqualTo(New).And.Property("IsPresented").False);
        Assert.That(diagnosis.Comparisons[1], Has.Property("Value").EqualTo(New).And.Property("Against").EqualTo(Old).And.Property("IsPresented").True);
        Assert.That(diagnosis.Gesture, Is.Not.Null);
        Assert.That(diagnosis.Blocker, Is.Null);
    }

    [Test]
    public async Task DiagnoseAsync_WhenNotAdminInfra_ShouldBlock() =>
        Assert.That((await Fix().Fix.DiagnoseAsync(Context(Operator), CancellationToken.None)).Blocker, Is.EqualTo("Réservé à l'admin infra sur tout."));

    [Test]
    public async Task DiagnoseAsync_WhenNothingRefused_ShouldBlock() =>
        Assert.That((await Fix().Fix.DiagnoseAsync(Context(Admin, "pve9"), CancellationToken.None)).Blocker, Does.StartWith("Plus de certificat refusé pour cet IPMI : relancez la vérific"));

    [Test]
    public async Task ApplyAsync_WhenAdminInfra_ShouldArmThenAcceptPresentedFingerprint()
    {
        var (fix, store, _) = Fix();

        await fix.ApplyAsync(Context(Admin), CancellationToken.None);

        Assert.That(store.Calls, Is.EqualTo(new[] { "arm", $"accept pve2 {New} {Admin.Email}" }));
    }

    [Test]
    public void ApplyAsync_WhenNotAdminInfra_ShouldRefuseWithoutTouchingAnything()
    {
        var (fix, store, _) = Fix();

        Assert.That(() => fix.ApplyAsync(Context(Operator), CancellationToken.None), Throws.InstanceOf<ApiException>());
        Assert.That(store.Calls, Is.Empty);
    }

    [Test]
    public void ApplyAsync_WhenArmingRefused_ShouldNotAccept()
    {
        var (fix, store, clients) = Fix();
        clients.EnsureArmedAsync(Dc, Admin, Arg.Any<OperationCode?>(), Arg.Any<CancellationToken>()).Returns(Task.FromException(new InvalidOperationException("not armed")));

        Assert.That(() => fix.ApplyAsync(Context(Admin), CancellationToken.None), Throws.InstanceOf<InvalidOperationException>());
        Assert.That(store.Calls, Has.None.StartsWith("accept"));
    }
}

/// <summary>Fingerprints in memory: a pve2 IPMI with a refused certificate; records the calls (the interface is internal, NSubstitute does not
/// see it).</summary>
internal sealed class FakeIpmiCertificates : IIpmiCertificateStore
{
    public List<string> Calls { get; } = [];
    public List<NodeManagementCardRow> Rows { get; } =
    [
        new() { DatacenterId = "dc1", Node = "pve2", Address = "10.0.0.2", Username = "u", Password = "p",
            CertificateFingerprint = "E0:90:DA:E9:B1:95:AC:44:D7:D2:71:2B:11:F9:5D:2A:07:3C:87:36:00:67:18:7B:AC:F6:EA:DD:5B:42:09:A0",
            PresentedFingerprint = "EC:08:02:A4:01:D3:C6:A4:C8:29:51:72:F8:7A:9E:05:98:F3:A1:3D:41:6C:A9:C9:B1:24:0C:73:F8:1E:81:B5" }
    ];

    public Task PinAsync(string datacenterId, string node, string fingerprint, CancellationToken ct) => Task.CompletedTask;
    public Task RecordChangedAsync(DatacenterRecord datacenter, string node, string presented, CancellationToken ct) => Task.CompletedTask;
    public Task ClearPresentedAsync(string datacenterId, string node, string pinned, CancellationToken ct) => Task.CompletedTask;
    public Task<IReadOnlyList<NodeManagementCardRow>> ChangedAsync(string datacenterId, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<NodeManagementCardRow>>(Rows.Where(r => r.DatacenterId == datacenterId).ToList());

    public Task<bool> AcceptAsync(DatacenterRecord datacenter, string node, string presented, AppUser user, CancellationToken ct)
    {
        Calls.Add($"accept {node} {presented} {user.Email}");
        return Task.FromResult(true);
    }
}
