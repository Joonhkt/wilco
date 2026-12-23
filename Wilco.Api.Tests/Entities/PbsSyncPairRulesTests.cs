using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     "Sync to / from another PBS": direction, names set by wilco, refusal before any write (same server, missing
///     datastore, remote of the same name elsewhere, invalid job), plan (remote kept or token replaced), token rights and volume read from the log.
/// </summary>
[TestFixture]
public sealed class PbsSyncPairRulesTests
{
    private static readonly PbsSyncEndpoint _Paris = new("p1", "PBS Paris", "pbs-paris.lan", 8007, "aa:bb");
    private static readonly PbsSyncEndpoint _Lyon = new("p2", "PBS Lyon", "pbs-lyon.lan", 8007, null);
    private static readonly string[] _ParisStores = ["backups", "archive"];
    private static readonly string[] _LyonStores = ["copies"];

    private static readonly PbsSyncPairRequest _Request = new()
    {
        OtherServerId = "p2", Direction = PbsSyncDirection.To, SourceStore = "backups", TargetStore = "copies", JobId = "copie-paris", Schedule = "daily"
    };

    private static string F(string format, params object[] args) => string.Format(CultureInfo.CurrentCulture, format, args);

    private static string? Refusal(PbsSyncPairRequest request, IReadOnlyCollection<PbsRemoteDto>? remotes = null, IReadOnlyCollection<PbsJobConfigDto>? jobs = null,
        PbsSyncEndpoint? target = null) =>
        PbsSyncPairRules.Refusal(_Paris, target ?? _Lyon, request, _ParisStores, _LyonStores, remotes ?? [], jobs ?? []);

    [Test]
    public void Ends_WhenTheDirectionIsFrom_ShouldMakeTheOpenPbsTheTarget()
    {
        Assert.That(PbsSyncPairRules.Ends("ici", "autre", PbsSyncDirection.To), Is.EqualTo(("ici", "autre")));
        Assert.That(PbsSyncPairRules.Ends("ici", "autre", PbsSyncDirection.From), Is.EqualTo(("autre", "ici")));
    }

    [Test]
    public void Names_WhenTheServerNamesHaveAccentsAndSpaces_ShouldBeSafePbsIds()
    {
        Assert.Multiple(() =>
        {
            Assert.That(PbsSyncPairRules.RemoteName("PBS Évry (site 2)"), Is.EqualTo("wilco-pbs-evry-site-2"));
            Assert.That(PbsSyncPairRules.TokenId(PbsSyncPairRules.TokenName(_Lyon)), Does.Match("^wilco-sync@pbs!to-pbs-lyon-[0-9a-f]{8}$"));
            Assert.That(PbsSyncPairRules.RemoteName(new string('x', 60)), Has.Length.EqualTo(PbsConfigRules.MaxJobIdLength));
            Assert.That(PbsSyncPairRules.RemoteName("***"), Is.EqualTo("wilco-pbs"));
            Assert.That(PbsConfigRules.Name(PbsSyncPairRules.RemoteName("Sauvegardes — Hors site n°3")), Is.Null);
        });
    }

    [Test]
    public void AclPath_WhenANamespaceIsRead_ShouldLimitTheRoleToIt()
    {
        Assert.That(PbsSyncPairRules.AclPath("backups", ""), Is.EqualTo("/datastore/backups"));
        Assert.That(PbsSyncPairRules.AclPath("backups", "clients/lima"), Is.EqualTo("/datastore/backups/clients/lima"));
    }

    [Test]
    public void Refusal_WhenTheRequestIsComplete_ShouldAccept() => Assert.That(Refusal(_Request), Is.Null);

    [Test]
    public void Refusal_WhenBothEndsAreTheSameServer_ShouldRefuse()
    {
        Assert.That(Refusal(_Request, target: _Paris), Is.EqualTo(Messages.PbsSync_SameServer));
        Assert.That(Refusal(_Request, target: _Lyon with { Host = "PBS-PARIS.lan" }), Is.EqualTo(Messages.PbsSync_SameServer), "déclaré deux fois");
        Assert.That(Refusal(_Request, target: _Lyon with { Host = "pbs-paris.lan", Port = 8008 }), Is.Null, "même hôte, autre port");
    }

    [Test]
    public void Refusal_WhenADatastoreIsMissing_ShouldNameItAndItsServer()
    {
        Assert.That(Refusal(_Request with { SourceStore = "gone" }), Is.EqualTo(F(Messages.PbsSync_StoreMissing, "gone", "PBS Paris")));
        Assert.That(Refusal(_Request with { TargetStore = "gone" }), Is.EqualTo(F(Messages.PbsSync_StoreMissing, "gone", "PBS Lyon")));
    }

    [Test]
    public void Refusal_WhenTheRemoteNameAlreadyPointsElsewhere_ShouldRefuse()
    {
        PbsRemoteDto[] elsewhere = [new() { Name = "wilco-pbs-paris", Host = "10.0.0.9", AuthId = "sync@pbs" }];
        PbsRemoteDto[] ours = [new() { Name = "wilco-pbs-paris", Host = "pbs-paris.lan", AuthId = "wilco-sync@pbs!to-pbs-lyon" }];

        Assert.That(Refusal(_Request, elsewhere), Is.EqualTo(F(Messages.PbsSync_RemoteConflict, "wilco-pbs-paris", "PBS Lyon")));
        Assert.That(Refusal(_Request, ours), Is.Null, "remote déjà posé par wilco : gardé");
    }

    [Test]
    public void Refusal_WhenTheJobIsInvalid_ShouldUseTheJobsTabRules()
    {
        PbsJobConfigDto[] jobs = [new() { Kind = PbsJobKind.Sync, Id = "copie-paris", Store = "copies" }];

        Assert.Multiple(() =>
        {
            Assert.That(Refusal(_Request, jobs: jobs), Is.EqualTo(F(Messages.PbsConfig_JobExists, "copie-paris")));
            Assert.That(Refusal(_Request with { Schedule = "" }), Is.EqualTo(Messages.PbsConfig_Schedule));
            Assert.That(Refusal(_Request with { JobId = "a b" }), Is.EqualTo(Messages.PbsConfig_Name));
            Assert.That(Refusal(_Request with { RemoveVanished = true }), Is.EqualTo(F(Messages.PbsConfig_VanishedConfirm, "copie-paris")));
            Assert.That(Refusal(_Request with { RemoveVanished = true, Confirm = "copie-paris" }), Is.Null);
            Assert.That(Refusal(_Request with { Direction = (PbsSyncDirection)7 }), Is.EqualTo(Messages.PbsSync_Direction));
        });
    }

    [Test]
    public void Plan_WhenNothingExists_ShouldCreateUserTokenRemoteAndJob()
    {
        var plan = PbsSyncPairRules.Plan(_Paris, _Lyon, _Request with { SourceNs = "clients" }, [], userExists: false, tokenExists: false);

        Assert.Multiple(() =>
        {
            Assert.That(plan.CreateUser, Is.True);
            Assert.That(plan.CreateRemote, Is.True);
            Assert.That(plan.ReplaceToken, Is.False);
            Assert.That(plan.TokenId, Is.EqualTo(PbsSyncPairRules.TokenId(PbsSyncPairRules.TokenName(_Lyon))));
            Assert.That(plan.AclPath, Is.EqualTo("/datastore/backups/clients"));
            Assert.That(plan.Job.Remote, Is.EqualTo("wilco-pbs-paris"));
            Assert.That(plan.Job.RemoteStore, Is.EqualTo("backups"));
            Assert.That(plan.Job.RemoteNs, Is.EqualTo("clients"));
            Assert.That(plan.Job.Store, Is.EqualTo("copies"));
            Assert.That(plan.Job.Kind, Is.EqualTo(PbsJobKind.Sync));
        });
    }

    [Test]
    public void Plan_WhenTheTokenExistsWithoutItsRemote_ShouldReplaceIt()
    {
        var plan = PbsSyncPairRules.Plan(_Paris, _Lyon, _Request, [], userExists: true, tokenExists: true);

        Assert.That((plan.CreateUser, plan.CreateRemote, plan.ReplaceToken), Is.EqualTo((false, true, true)));
    }

    [Test]
    public void Plan_WhenOurRemoteIsAlreadyThere_ShouldKeepItAndTheToken()
    {
        PbsRemoteDto[] ours = [new() { Name = "wilco-pbs-paris", Host = "pbs-paris.lan", Port = 8007, AuthId = PbsSyncPairRules.TokenId(PbsSyncPairRules.TokenName(_Lyon)) }];

        var plan = PbsSyncPairRules.Plan(_Paris, _Lyon, _Request, ours, userExists: true, tokenExists: true);

        Assert.That((plan.CreateRemote, plan.ReplaceToken), Is.EqualTo((false, false)));
    }

    // Security: two targets with the same short name each have their own token; a sync set up before (old name) is kept as is.
    [Test]
    public void TokenName_WhenTwoTargetsShareTheShortName_ShouldDifferAndKeepOldRemotes()
    {
        var lyonBis = new PbsSyncEndpoint("p3", "PBS LYON", "pbs-lyon2.lan", 8007, null);
        var longName = new PbsSyncEndpoint("p4", new string('x', 60), "pbs-x.lan", 8007, null);
        PbsRemoteDto[] legacy = [new() { Name = "wilco-pbs-paris", Host = "pbs-paris.lan", Port = 8007, AuthId = "wilco-sync@pbs!to-pbs-lyon" }];

        var plan = PbsSyncPairRules.Plan(_Paris, _Lyon, _Request, legacy, userExists: true, tokenExists: true);

        Assert.Multiple(() =>
        {
            Assert.That(PbsSyncPairRules.TokenName(lyonBis), Is.Not.EqualTo(PbsSyncPairRules.TokenName(_Lyon)));
            Assert.That(PbsSyncPairRules.TokenName(_Lyon), Is.EqualTo(PbsSyncPairRules.TokenName(_Lyon with { Host = "autre" })), "stable");
            Assert.That(PbsSyncPairRules.TokenName(longName), Has.Length.LessThanOrEqualTo(PbsConfigRules.MaxJobIdLength));
            Assert.That(PbsConfigRules.Name(PbsSyncPairRules.TokenName(longName)), Is.Null, "identifiant sûr de PBS");
            Assert.That((plan.CreateRemote, plan.ReplaceToken, plan.TokenId), Is.EqualTo((false, false, "wilco-sync@pbs!to-pbs-lyon")), "ancien remote gardé");
            Assert.That(Refusal(_Request, legacy), Is.Null);
        });
    }

    [Test]
    public void MissingRights_WhenTheTokenLacksSomething_ShouldNameEachPrivilegePathAndServer()
    {
        var none = new HashSet<string>();
        var all = new HashSet<string> { "Sys.Audit", "Permissions.Modify", "Remote.Modify" };

        var missing = PbsSyncPairRules.MissingRights("PBS Paris", path => path == "/access/users" ? all : none, "PBS Lyon", _ => none);

        Assert.Multiple(() =>
        {
            Assert.That(missing, Is.EqualTo(new[]
            {
                F(Messages.PbsSync_RightOn, "Permissions.Modify", "/access/acl", "PBS Paris"), F(Messages.PbsSync_RightOn, "Remote.Modify", "/remote", "PBS Lyon")
            }));
            Assert.That(PbsSyncPairRules.MissingRights("a", _ => all, "b", _ => all), Is.Empty);
        });
    }

    [Test]
    public void Transferred_WhenTheLogHasASummary_ShouldReadBytesAndChunks()
    {
        string[] log =
        [
            "Starting sync job 'remote:paris:backups::copie-paris'", "sync group vm/101", "Finished syncing root namespace, current progress: 1 groups, 3 snapshots",
            "Summary: sync job pulled 1.5 GiB in 300 chunks (average rate: 120.3 MiB/s)", "TASK OK"
        ];

        Assert.Multiple(() =>
        {
            Assert.That(PbsSyncPairRules.Transferred(log), Is.EqualTo(((long)(1.5 * 1024 * 1024 * 1024), 300)));
            Assert.That(PbsSyncPairRules.Transferred(["sync job pulled 0 B in 0 chunks"]), Is.EqualTo((0L, 0)));
            Assert.That(PbsSyncPairRules.Transferred(["TASK ERROR: connection refused"]), Is.Null);
        });
    }

    [Test]
    public void IsRunOf_WhenTheWorkerIdEndsWithTheJob_ShouldMatchOnlyIt()
    {
        Assert.Multiple(() =>
        {
            Assert.That(PbsSyncPairRules.IsRunOf("offsite:archive:backups::s-offsite", "s-offsite"), Is.True);
            Assert.That(PbsSyncPairRules.IsRunOf("offsite:archive:backups::xs-offsite", "s-offsite"), Is.False);
            Assert.That(PbsSyncPairRules.IsRunOf(null, "s-offsite"), Is.False);
        });
    }

    // Source renamed: the remote already set up (other name) to the same host and port with our token is reused, the token is not removed.
    [Test]
    public void Plan_WhenSourceRenamed_ShouldReuseExistingRemoteAndKeepSharedToken()
    {
        var renamed = _Paris with { Name = "PBS Paris 2" };
        PbsRemoteDto[] old = [new() { Name = "wilco-pbs-paris", Host = "pbs-paris.lan", Port = 8007, AuthId = PbsSyncPairRules.TokenId(PbsSyncPairRules.TokenName(_Lyon)) }];

        var plan = PbsSyncPairRules.Plan(renamed, _Lyon, _Request, old, userExists: true, tokenExists: true);

        Assert.Multiple(() =>
        {
            Assert.That((plan.CreateRemote, plan.ReplaceToken), Is.EqualTo((false, false)));
            Assert.That(plan.RemoteName, Is.EqualTo("wilco-pbs-paris"));
            Assert.That(plan.Job.Remote, Is.EqualTo("wilco-pbs-paris"));
            Assert.That(PbsSyncPairRules.Refusal(renamed, _Lyon, _Request, _ParisStores, _LyonStores, old, []), Is.Null);
        });
    }

    // The source changed address and name: the earlier remote still reads it at the old address with wilco's token (same pinned fingerprint).
    [Test]
    public void Refusal_WhenSourceMovedAndOldRemoteKeepsOurToken_ShouldRefuseBeforeReplacingTheToken()
    {
        var moved = _Paris with { Name = "PBS Paris 2", Host = "pbs-paris-2.lan" };
        PbsRemoteDto[] old = [new() { Name = "wilco-pbs-paris", Host = "pbs-paris.lan", Port = 8007, AuthId = PbsSyncPairRules.TokenId(PbsSyncPairRules.TokenName(_Lyon)), Fingerprint = "AA:BB" }];

        Assert.That(PbsSyncPairRules.Refusal(moved, _Lyon, _Request, _ParisStores, _LyonStores, old, []),
            Is.EqualTo(F(Messages.PbsSync_RemoteMoved, "wilco-pbs-paris", "PBS Lyon", "PBS Paris 2", "pbs-paris.lan")));
    }

    // Same token (it depends only on the target) but another fingerprint: it is another source to the same target, nothing to protect.
    [Test]
    public void Refusal_WhenOtherRemoteWithOurTokenHasAnotherFingerprint_ShouldNotRefuse()
    {
        PbsRemoteDto[] other = [new() { Name = "wilco-pbs-autre", Host = "pbs-autre.lan", Port = 8007, AuthId = PbsSyncPairRules.TokenId(PbsSyncPairRules.TokenName(_Lyon)), Fingerprint = "cc:dd" }];
        var plan = PbsSyncPairRules.Plan(_Paris, _Lyon, _Request, other, userExists: true, tokenExists: true);

        Assert.Multiple(() =>
        {
            Assert.That(Refusal(_Request, other), Is.Null);
            Assert.That(PbsSyncPairRules.Refusal(_Paris, _Lyon with { }, _Request, _ParisStores, _LyonStores, other, []), Is.Null);
            Assert.That((plan.CreateRemote, plan.ReplaceToken), Is.EqualTo((true, true)), "plan inchangé");
        });
    }

    // Source without a pinned fingerprint: a remote with wilco's token to an address that is no known PBS is perhaps the earlier source.
    [Test]
    public void Refusal_WhenSourceHasNoFingerprintAndOurTokenTargetsAnUnknownAddress_ShouldRefuse()
    {
        var source = _Paris with { Fingerprint = null };
        PbsRemoteDto[] old = [new() { Name = "wilco-pbs-ancien", Host = "pbs-paris-old.lan", Port = 8007, AuthId = PbsSyncPairRules.TokenId(PbsSyncPairRules.TokenName(_Lyon)) }];
        PbsSyncEndpoint[] known = [source, _Lyon];

        Assert.That(PbsSyncPairRules.Refusal(source, _Lyon, _Request, _ParisStores, _LyonStores, old, [], known),
            Is.EqualTo(F(Messages.PbsSync_RemoteUnknown, "wilco-pbs-ancien", "PBS Lyon", "pbs-paris-old.lan", "PBS Paris")));
    }

    // Same case, but the address is that of another known PBS: it is the sync of another source to the same target.
    [Test]
    public void Refusal_WhenOurTokenTargetsAnotherKnownPbs_ShouldNotRefuse()
    {
        var source = _Paris with { Fingerprint = null };
        var other = new PbsSyncEndpoint("p3", "PBS Autre", "pbs-autre.lan", 8007, null);
        PbsRemoteDto[] remotes = [new() { Name = "wilco-pbs-autre", Host = "pbs-autre.lan", Port = 8007, AuthId = PbsSyncPairRules.TokenId(PbsSyncPairRules.TokenName(_Lyon)) }];

        Assert.That(PbsSyncPairRules.Refusal(source, _Lyon, _Request, _ParisStores, _LyonStores, remotes, [], [source, _Lyon, other]), Is.Null);
    }

    // The remote of another source targets this PBS by its IP address, wilco knows it by its name: same server, alias recognized.
    [Test]
    public void Aliases_WhenRemoteUsesTheIpOfAKnownPbs_ShouldCountItAsKnown()
    {
        var source = _Paris with { Fingerprint = null };
        var other = new PbsSyncEndpoint("p3", "PBS Autre", "pbs-autre.lan", 8007, null);
        PbsRemoteDto[] remotes = [new() { Name = "wilco-pbs-autre", Host = "192.0.2.30", Port = 8007, AuthId = PbsSyncPairRules.TokenId(PbsSyncPairRules.TokenName(_Lyon)) }];
        System.Net.IPAddress[] Addresses(string host) => host == "pbs-autre.lan" ? [System.Net.IPAddress.Parse("192.0.2.30")] : [];

        var known = PbsSyncPairRules.WithAliases([source, _Lyon, other], remotes, Addresses);

        Assert.That(PbsSyncPairRules.Refusal(source, _Lyon, _Request, _ParisStores, _LyonStores, remotes, [], known), Is.Null);
    }
}
