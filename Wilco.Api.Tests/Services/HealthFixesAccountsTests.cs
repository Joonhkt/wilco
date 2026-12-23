using Wilco.Connecteur.Proxmox;
using System.Net;
using System.Text.Json;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Services;

/// <summary>"Accounts and capacity" actions of Health: pure core, diagnosis and application of "Disable the accounts".</summary>
[TestFixture]
public sealed class HealthFixesAccountsTests
{
    private const string Users = """
        [{"userid":"root@pam","enable":1,"expire":0},{"userid":"manager@pve","enable":1,"expire":0},{"userid":"admin@pve","enable":1,"expire":0},
         {"userid":"vieux@pve","enable":1,"expire":0},{"userid":"robot@pve","enable":1,"expire":0,"tokens":[{"tokenid":"ci"}]},
         {"userid":"ancien@pve","enable":0,"expire":0}]
        """;

    private const string Recent = """[{"n":1,"t":"Oct 30 09:40:27 n1 pvedaemon[1209]: <root@pam> successful auth for user 'admin@pve'"}]""";
    private const string Older = """[{"n":1,"t":"Jun 02 07:58:11 n1 pvedaemon[1105]: starting server"}]""";
    private const string NoContent = """[{"n":0,"t":"no content"}]""";

    private static readonly AppUser Admin = new("user:jules", "jules@example.com", [UserRoles.DevOps], null, null);
    private static readonly AppUser Operator = new("user:op", "op@example.com", [], null, null);

    private static HealthFixContext Context(AppUser user, string? shown = null) =>
        new(user, "dc1", new HealthFindingDto { Category = "c", Title = "t", Detail = "d", Check = HealthCheckIds.TwoFactor }, Shown: shown);

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    [Test]
    public async Task AllRules()
    {
        await Scenarios.RunAsync(
            ("CodeMatches_WhenTheCodeIsFromTheShownSecretWithinOnePeriod_ShouldAcceptElseRefuse", () => { CodeMatches_WhenTheCodeIsFromTheShownSecretWithinOnePeriod_ShouldAcceptElseRefuse(); return Task.CompletedTask; }),
            ("RootTotp_WhenNotAdminInfraOrTheCodeIsWrong_ShouldRefuseBeforeAnyWrite", RootTotp_WhenNotAdminInfraOrTheCodeIsWrong_ShouldRefuseBeforeAnyWrite),
            ("RowGestureOf_WhenTheDiagnosisHasNoGestureOrIsBlocked_ShouldNotPromiseAVerb", () => { RowGestureOf_WhenTheDiagnosisHasNoGestureOrIsBlocked_ShouldNotPromiseAVerb(); return Task.CompletedTask; }),
            ("Diagnose_WhenRootLacksTwoFactorAndOthersCanBeDisabled_ShouldOfferBothAndLetTheOthersBeDisabled", Diagnose_WhenRootLacksTwoFactorAndOthersCanBeDisabled_ShouldOfferBothAndLetTheOthersBeDisabled),
            ("Diagnose_WhenRootLacksTwoFactor_ShouldProposeToSetItFirstAndReadNoLog", Diagnose_WhenRootLacksTwoFactor_ShouldProposeToSetItFirstAndReadNoLog),
            ("Diagnose_WhenLightRead_ShouldReadNoLogAndKeepTheAccountsVerb", Diagnose_WhenLightRead_ShouldReadNoLogAndKeepTheAccountsVerb),
            ("RowSolutionOf_WhenTheDiagnosisOpensRootTwoFactor_ShouldNameThatGestureNotDisableAccounts", () => { RowSolutionOf_WhenTheDiagnosisOpensRootTwoFactor_ShouldNameThatGestureNotDisableAccounts(); return Task.CompletedTask; }),
            ("RowGestureOf_WhenACorosyncBlockerIsFixableInTheWindow_ShouldKeepTheVerbActive", () => { RowGestureOf_WhenACorosyncBlockerIsFixableInTheWindow_ShouldKeepTheVerbActive(); return Task.CompletedTask; }),
            ("Touchable_WhenRootTheWilcoTokenAccountOrATokenHolderIsMissing_ShouldNeverOfferThemEvenWhenInactive", () => { Touchable_WhenRootTheWilcoTokenAccountOrATokenHolderIsMissing_ShouldNeverOfferThemEvenWhenInactive(); return Task.CompletedTask; }),
            ("Diagnose_WhenAnAccountHasNoLoginInTheCoveredLog_ShouldProposeToDisableItAndNameWhoLosesAccess", Diagnose_WhenAnAccountHasNoLoginInTheCoveredLog_ShouldProposeToDisableItAndNameWhoLosesAccess),
            ("Diagnose_WhenOthersChosenAndTheOnlyOtherAccountIsActive_ShouldBlockWithTheActiveMessageNotTheRootOne", Diagnose_WhenOthersChosenAndTheOnlyOtherAccountIsActive_ShouldBlockWithTheActiveMessageNotTheRootOne),
            ("Apply_WhenAdminSawTheList_ShouldDisableOnlyThoseAccountsAndAudit", Apply_WhenAdminSawTheList_ShouldDisableOnlyThoseAccountsAndAudit),
            ("Plan_WhenRootTokenAccountsAndActiveUsersLackTwoFactor_ShouldOnlyDisableTheInactiveOthers", () => { Plan_WhenRootTokenAccountsAndActiveUsersLackTwoFactor_ShouldOnlyDisableTheInactiveOthers(); return Task.CompletedTask; }),
            ("Apply_WhenTheListChangedOrTheUserIsNotAdmin_ShouldRefuseWithoutWriting", Apply_WhenTheListChangedOrTheUserIsNotAdmin_ShouldRefuseWithoutWriting),
            ("Diagnose_WhenANodeIsOffline_ShouldBlock", () => Diagnose_WhenInactivityIsNotProven_ShouldBlockWithoutGesture("offline")),
            ("Diagnose_WhenTheLogIsShorterThanThePeriod_ShouldBlock", () => Diagnose_WhenInactivityIsNotProven_ShouldBlockWithoutGesture("short")),
            ("Diagnose_WhenTheLogReachesTheLimit_ShouldBlock", () => Diagnose_WhenInactivityIsNotProven_ShouldBlockWithoutGesture("full")),
            ("Diagnose_WhenTheLogIsUnreadable_ShouldBlock", () => Diagnose_WhenInactivityIsNotProven_ShouldBlockWithoutGesture("syslog403")),
            ("Apply_WhenRootLacksTwoFactorAndNothingWasChosen_ShouldRefuseTheGenericGestureWithoutWriting", Apply_WhenRootLacksTwoFactorAndNothingWasChosen_ShouldRefuseTheGenericGestureWithoutWriting),
            ("RootNode_WhenSomeNodesAreOfflineOrNotJoined_ShouldPickTheFirstOnlineJoinedOne", () => { RootNode_WhenSomeNodesAreOfflineOrNotJoined_ShouldPickTheFirstOnlineJoinedOne(); return Task.CompletedTask; }),
            ("RootTotpDtos_WhenPrinted_ShouldNeverShowTheSecretTheAddressNorTheCodes", () => { RootTotpDtos_WhenPrinted_ShouldNeverShowTheSecretTheAddressNorTheCodes(); return Task.CompletedTask; }),
            ("Apply_WhenProxmoxRefuses_ShouldAuditTheFailureAndThrow", Apply_WhenProxmoxRefuses_ShouldAuditTheFailureAndThrow),
            ("LoggedIn_WhenPvedaemonLogsAuths_ShouldListTheUsersAndIgnoreNoContent", () => { LoggedIn_WhenPvedaemonLogsAuths_ShouldListTheUsersAndIgnoreNoContent(); return Task.CompletedTask; }),
            ("IsInformationOnly_WhenCapacityIsOnlyConfigured_ShouldOpenNoWindow", () => { IsInformationOnly_WhenCapacityIsOnlyConfigured_ShouldOpenNoWindow(); return Task.CompletedTask; }));

        void CodeMatches_WhenTheCodeIsFromTheShownSecretWithinOnePeriod_ShouldAcceptElseRefuse()
        {
            var secret = TotpRules.NewSecret();
            var uri = TotpRules.Uri("Wilco Paris", "root@pam", secret);
            var now = DateTimeOffset.UtcNow;
            Assert.Multiple(() =>
            {
                Assert.That(TotpRules.SecretOf(uri), Is.EqualTo(secret));
                Assert.That(TotpRules.SecretOf("otpauth://totp/x?issuer=y"), Is.Null);
                Assert.That(AccountFixRules.CodeMatches(uri, TotpRules.Code(secret, now), now), Is.True);
                Assert.That(AccountFixRules.CodeMatches(uri, " " + TotpRules.Code(secret, now.AddSeconds(30)), now), Is.True, "période d'après");
                Assert.That(AccountFixRules.CodeMatches(uri, TotpRules.Code(secret, now.AddSeconds(-90)), now), Is.False, "trop ancien");
                Assert.That(AccountFixRules.CodeMatches(uri, TotpRules.Code(TotpRules.NewSecret(), now), now), Is.False, "autre secret");
                Assert.That(AccountFixRules.CodeMatches("http://x", TotpRules.Code(secret, now), now), Is.False);
                Assert.That(AccountFixRules.CodeMatches(uri, "12a456", now), Is.False);
            });
        }

        async Task RootTotp_WhenNotAdminInfraOrTheCodeIsWrong_ShouldRefuseBeforeAnyWrite()
        {
            var stub = new Stub { RootHasTfa = false };
            var (fix, audit, clients) = Build(stub);
            var secret = TotpRules.NewSecret();
            var uri = TotpRules.Uri("Wilco Paris", "root@pam", secret);
            var good = new RootTotpRequest { Uri = uri, Code = TotpRules.Code(secret, DateTimeOffset.UtcNow)! };
            Assert.That(async () => await fix.StartRootTotpAsync(Context(Operator), CancellationToken.None),
                Throws.InstanceOf<ApiException>().With.Property(nameof(ApiException.StatusCode)).EqualTo(403));
            Assert.That(async () => await fix.ApplyRootTotpAsync(Context(Operator), good, CancellationToken.None),
                Throws.InstanceOf<ApiException>().With.Property(nameof(ApiException.StatusCode)).EqualTo(403));
            Assert.That(async () => await fix.ApplyRootTotpAsync(Context(Admin), good with { Code = "000000" == good.Code ? "111111" : "000000" }, CancellationToken.None),
                Throws.InstanceOf<ApiException>().With.Property(nameof(ApiException.StatusCode)).EqualTo(400));
            Assert.That(stub.Writes, Is.Empty);
            clients.DidNotReceive().CreateWriter(Arg.Any<DatacenterRecord>(), Arg.Any<AppUser>());
            Assert.That(audit.ReceivedCalls(), Is.Empty);
        }

        void RowGestureOf_WhenTheDiagnosisHasNoGestureOrIsBlocked_ShouldNotPromiseAVerb()
        {
            static HealthFixDto Fix(string? gesture, string? blocker, bool existing = false) =>
                new() { Check = "account-2fa", Cause = "cause", Gesture = gesture, Blocker = blocker, Existing = existing };
            Assert.Multiple(() =>
            {
                Assert.That(HealthSolutionRules.RowGestureOf(null), Is.EqualTo(HealthSolutionRules.RowGesture.Verb), "pas encore lu");
                Assert.That(HealthSolutionRules.RowGestureOf(Fix(null, "Aucun compte à désactiver")), Is.EqualTo(HealthSolutionRules.RowGesture.ExplainOnly));
                Assert.That(HealthSolutionRules.RowGestureOf(Fix(null, null)), Is.EqualTo(HealthSolutionRules.RowGesture.ExplainOnly));
                Assert.That(HealthSolutionRules.RowGestureOf(Fix("Ajouter le lien", "Un seul réseau")), Is.EqualTo(HealthSolutionRules.RowGesture.Blocked));
                Assert.That(HealthSolutionRules.RowGestureOf(Fix("Désactiver les comptes", null)), Is.EqualTo(HealthSolutionRules.RowGesture.Verb));
                Assert.That(HealthSolutionRules.RowGestureOf(Fix("Ouvrir", null, existing: true)), Is.EqualTo(HealthSolutionRules.RowGesture.Verb));
                Assert.That(HealthSolutionRules.NeedsDiagnosis("account-2fa", []), Is.True);
                Assert.That(HealthSolutionRules.NeedsDiagnosis("backups-missing", []), Is.False, "geste direct");
            });
        }

        // <summary>Root without 2FA no longer blocks disabling the other accounts (emergency access kept without 2FA).</summary>
        async Task Diagnose_WhenRootLacksTwoFactorAndOthersCanBeDisabled_ShouldOfferBothAndLetTheOthersBeDisabled()
        {
            var stub = new Stub { RootHasTfa = false };
            var (fix, _, _) = Build(stub);
            var first = await fix.DiagnoseAsync(Context(Admin), CancellationToken.None);
            var others = await fix.DiagnoseAsync(Context(Admin, "accounts"), CancellationToken.None);
            await fix.ApplyAsync(Context(Admin, others.Shown), CancellationToken.None);
            Assert.Multiple(() =>
            {
                Assert.That(first, Has.Property(nameof(HealthFixDiagnosis.RootTotp)).True.And.Property(nameof(HealthFixDiagnosis.OtherAccounts)).True);
                Assert.That(first.OtherAccountsCount, Is.GreaterThan(0), "les autres comptes sans 2FA sont comptés");
                Assert.That(others.RootTotp, Is.False);
                Assert.That(others.Shown, Is.EqualTo("vieux@pve"));
                Assert.That(stub.Writes, Has.Count.EqualTo(1));
            });
        }

        async Task Diagnose_WhenRootLacksTwoFactor_ShouldProposeToSetItFirstAndReadNoLog()
        {
            var stub = new Stub { RootHasTfa = false };
            var (fix, _, _) = Build(stub);
            var diagnosis = await fix.DiagnoseAsync(Context(Admin), CancellationToken.None);
            var forOperator = await fix.DiagnoseAsync(Context(Operator), CancellationToken.None);
            Assert.Multiple(() =>
            {
                Assert.That(diagnosis.RootTotp, Is.True);
                Assert.That(diagnosis.Gesture, Is.EqualTo("Poser la 2FA de root"));
                Assert.That(diagnosis.Blocker, Is.Null);
                Assert.That(forOperator.Blocker, Is.Not.Null, "admin infra seulement");
                Assert.That(stub.Requests, Has.None.Contains("syslog"));
            });
        }

        // <summary>The light read of the line reads no log; root without 2FA keeps "Set up root 2FA" without a log.</summary>
        async Task Diagnose_WhenLightRead_ShouldReadNoLogAndKeepTheAccountsVerb()
        {
            var stub = new Stub();
            var (fix, _, _) = Build(stub);
            var light = await fix.DiagnoseAsync(Context(Admin) with { Light = true }, CancellationToken.None);
            // The right is also checked in the light read: "infra admin only" greys out the line's verb.
            var forOperator = await fix.DiagnoseAsync(Context(Operator) with { Light = true }, CancellationToken.None);
            Assert.Multiple(() =>
            {
                Assert.That(stub.Requests, Has.None.Contains("syslog"));
                Assert.That(light.Gesture, Is.EqualTo("Désactiver les comptes"));
                Assert.That(light.Blocker, Is.Null);
                Assert.That(forOperator.Blocker, Is.EqualTo(Messages.Sante_Fix_Accounts_AdminOnly), "admin infra seulement");
            });
        }

        void RowSolutionOf_WhenTheDiagnosisOpensRootTwoFactor_ShouldNameThatGestureNotDisableAccounts()
        {
            var disable = HealthSolutionRules.SettleOf("account-2fa", [new HealthItemDto { Label = "bob@pve" }])!;
            var root = HealthSolutionRules.RowSolutionOf(disable, new HealthFixDto { Check = "account-2fa", Cause = "c", Gesture = "Poser la 2FA de root", Icon = "bi-shield-lock", RootTotp = true });
            Assert.Multiple(() =>
            {
                Assert.That(disable.Label, Is.EqualTo("Désactiver les comptes"));
                Assert.That(root.Label, Is.EqualTo("Poser la 2FA de root"));
                Assert.That(root.Icon, Is.EqualTo("bi-shield-lock"));
                Assert.That(HealthSolutionRules.RowSolutionOf(disable, null).Label, Is.EqualTo("Désactiver les comptes"), "pas encore lu");
                Assert.That(HealthSolutionRules.RowSolutionOf(disable, new HealthFixDto { Check = "account-2fa", Cause = "c", Gesture = "Désactiver les comptes" }).Label, Is.EqualTo("Désactiver les comptes"));
            });
        }

        void RowGestureOf_WhenACorosyncBlockerIsFixableInTheWindow_ShouldKeepTheVerbActive()
        {
            var window = new HealthFixCorosyncDto(1, "10.0.1.0/24", [], [], []);
            Assert.Multiple(() =>
            {
                // Address refused or silent: the dialog (with its choice of network and address) exists, the button stays active.
                Assert.That(HealthSolutionRules.RowGestureOf(new HealthFixDto { Check = "corosync-single-link", Cause = "c", Gesture = "Ajouter le lien", Blocker = "Ne répond pas", Corosync = window }),
                    Is.EqualTo(HealthSolutionRules.RowGesture.Verb));
                // Hard block (node off, no common network): no dialog, button greyed out with the reason.
                Assert.That(HealthSolutionRules.RowGestureOf(new HealthFixDto { Check = "corosync-single-link", Cause = "c", Gesture = "Ajouter le lien", Blocker = "Nœud éteint" }),
                    Is.EqualTo(HealthSolutionRules.RowGesture.Blocked));
            });
        }

        void Touchable_WhenRootTheWilcoTokenAccountOrATokenHolderIsMissing_ShouldNeverOfferThemEvenWhenInactive()
        {
            string[] missing = ["root@pam", "manager@pve", "robot@pve", "vieux@pve"];
            var withTokens = AccountFixRules.WithTokens(Json(Users));
            Assert.That(withTokens, Does.Contain("robot@pve"));
            var touchable = AccountFixRules.Touchable(missing, "manager@pve", withTokens);
            Assert.That(touchable, Is.EqualTo(new[] { "vieux@pve" }));
            // Even without any sign-in in the log, the plan never disables those three.
            var plan = AccountFixRules.Plan(missing, "manager@pve", withTokens, new HashSet<string>());
            Assert.That(plan.Disable, Does.Not.Contain("root@pam").And.Not.Contain("manager@pve").And.Not.Contain("robot@pve"));
            Assert.That(AccountFixRules.Touchable(["root@pam"], null, new HashSet<string>()), Is.Empty);
        }

        async Task Diagnose_WhenAnAccountHasNoLoginInTheCoveredLog_ShouldProposeToDisableItAndNameWhoLosesAccess()
        {
            var (fix, _, _) = Build(new Stub());
            var diagnosis = await fix.DiagnoseAsync(Context(Admin), CancellationToken.None);
            Assert.That(diagnosis.Blocker, Is.Null);
            Assert.That(diagnosis.Gesture, Is.EqualTo("Désactiver les comptes"));
            Assert.That(diagnosis.Shown, Is.EqualTo("vieux@pve"));
            Assert.That(diagnosis.Cause, Does.Contain("vieux@pve").And.Contain("90"));
            Assert.That(diagnosis.RootTotp, Is.False);
            Assert.That(fix.IsSafeAuto, Is.False, "jamais fait seul");
        }

        // <summary>Root without 2FA and a single other account, signed in recently: the "inactive accounts" choice says nothing is disabled, not the
        // root sentence.</summary>
        async Task Diagnose_WhenOthersChosenAndTheOnlyOtherAccountIsActive_ShouldBlockWithTheActiveMessageNotTheRootOne()
        {
            var stub = new Stub { RootHasTfa = false, UsersJson = """[{"userid":"root@pam","enable":1,"expire":0},{"userid":"admin@pve","enable":1,"expire":0}]""" };
            var (fix, _, _) = Build(stub);
            var chosen = await fix.DiagnoseAsync(Context(Admin, "accounts"), CancellationToken.None);
            Assert.Multiple(() =>
            {
                Assert.That(chosen.Blocker, Does.Not.Contain("QR"));
                Assert.That(chosen.Blocker, Does.Contain("rien n'est désactivé"));
            });
        }

        async Task Apply_WhenAdminSawTheList_ShouldDisableOnlyThoseAccountsAndAudit()
        {
            var stub = new Stub();
            var (fix, audit, clients) = Build(stub);
            await fix.ApplyAsync(Context(Admin, "vieux@pve"), CancellationToken.None);
            Assert.That(stub.Writes, Is.EqualTo(new[] { "PUT access/users/vieux@pve enable=0" }));
            clients.Received(1).CreateWriter(Arg.Any<DatacenterRecord>(), Admin);
            await audit.Received(1).LogAsync(Admin, AuditActions.ProxmoxUserDisable, AuditEntityTypes.Datacenter, "dc1",
                Arg.Is<AuditContext>(c => c.Success && c.EntityName == "vieux@pve"));
        }

        void Plan_WhenRootTokenAccountsAndActiveUsersLackTwoFactor_ShouldOnlyDisableTheInactiveOthers()
        {
            string[] missing = ["admin@pve", "manager@pve", "robot@pve", "root@pam", "vieux@pve"];
            var plan = AccountFixRules.Plan(missing, "manager@pve", AccountFixRules.WithTokens(Json(Users)), new HashSet<string> { "admin@pve" });
            Assert.That(plan.Disable, Is.EqualTo(new[] { "vieux@pve" }));
            Assert.That(plan.Kept, Is.EqualTo(new[] { "admin@pve", "manager@pve", "robot@pve", "root@pam" }));
            Assert.That(plan.Root, Is.True);
        }

        async Task Apply_WhenTheListChangedOrTheUserIsNotAdmin_ShouldRefuseWithoutWriting()
        {
            var stub = new Stub();
            var (fix, _, _) = Build(stub);
            Assert.That(async () => await fix.ApplyAsync(Context(Admin, "autre@pve"), CancellationToken.None), Throws.InstanceOf<ApiException>());
            Assert.That(async () => await fix.ApplyAsync(Context(Operator, "vieux@pve"), CancellationToken.None), Throws.InstanceOf<ApiException>());
            Assert.That(stub.Writes, Is.Empty);
        }

        async Task Diagnose_WhenInactivityIsNotProven_ShouldBlockWithoutGesture(string fault)
        {
            var (fix, _, _) = Build(new Stub { Fault = fault });
            var diagnosis = await fix.DiagnoseAsync(Context(Admin), CancellationToken.None);
            Assert.That(diagnosis.Blocker, Is.Not.Null);
            Assert.That(diagnosis.Gesture, Is.Null);
        }

        async Task Apply_WhenRootLacksTwoFactorAndNothingWasChosen_ShouldRefuseTheGenericGestureWithoutWriting()
        {
            var stub = new Stub { RootHasTfa = false };
            var (fix, _, _) = Build(stub);
            Assert.That(async () => await fix.ApplyAsync(Context(Admin), CancellationToken.None), Throws.InstanceOf<ApiException>());
            Assert.That(stub.Writes, Is.Empty);
        }

        void RootNode_WhenSomeNodesAreOfflineOrNotJoined_ShouldPickTheFirstOnlineJoinedOne()
        {
            string[] nodes = ["n3", "n2", "n0"]; // n1 off: absent from the online nodes
            var joined = new Dictionary<string, int?> { ["n1"] = 50, ["n2"] = 50, ["n3"] = 49 };
            Assert.That(AccountFixRules.RootNode(nodes, joined), Is.EqualTo("n2"));
            Assert.That(AccountFixRules.RootNode(nodes, new Dictionary<string, int?>()), Is.Null);
        }

        void RootTotpDtos_WhenPrinted_ShouldNeverShowTheSecretTheAddressNorTheCodes()
        {
            var secret = new RootTotpSecretDto { Secret = "KZXW6YTBOI4Q2NBR", Uri = "otpauth://totp/x?secret=KZXW6YTBOI4Q2NBR", Node = "n1" };
            var request = new RootTotpRequest { Uri = secret.Uri, Code = "482916" };
            var result = new RootTotpResultDto { Node = "n1", RecoveryCodes = ["4f9a-1c7e"] };
            Assert.That($"{secret} {request} {result}", Does.Not.Contain("KZXW").And.Not.Contain("482916").And.Not.Contain("4f9a"));
        }

        async Task Apply_WhenProxmoxRefuses_ShouldAuditTheFailureAndThrow()
        {
            var stub = new Stub { Fault = "put500" };
            var (fix, audit, _) = Build(stub);
            Assert.That(async () => await fix.ApplyAsync(Context(Admin, "vieux@pve"), CancellationToken.None), Throws.InstanceOf<ApiException>());
            await audit.Received(1).LogAsync(Admin, AuditActions.ProxmoxUserDisable, AuditEntityTypes.Datacenter, "dc1", Arg.Is<AuditContext>(c => !c.Success));
        }

        void LoggedIn_WhenPvedaemonLogsAuths_ShouldListTheUsersAndIgnoreNoContent()
        {
            Assert.That(AccountFixRules.LoggedIn(Json(Recent)), Is.EquivalentTo(new[] { "admin@pve" }));
            Assert.That(AccountFixRules.Count(Json(NoContent)), Is.Zero);
            Assert.That(AccountFixRules.Count(Json(Older)), Is.EqualTo(1));
        }

        void IsInformationOnly_WhenCapacityIsOnlyConfigured_ShouldOpenNoWindow()
        {
            Assert.That(HealthSolutionRules.IsInformationOnly("capacity-n1-configured"), Is.True);
            Assert.That(HealthSolutionRules.IsInformationOnly(HealthCheckIds.TwoFactor), Is.False);
        }
    }

    private static (AccountTwoFactorFix Fix, IAuditService Audit, IProxmoxClientFactory Clients) Build(Stub stub)
    {
        var datacenters = Substitute.For<IDatacenterRepository>();
        datacenters.GetAsync("dc1", Arg.Any<CancellationToken>()).Returns(TestData.Datacenter());
        var client = DirectProxmox.Client(new ProxmoxConnection
            {
                DatacenterId = "dc1", DatacenterName = "Paris", ApiUrl = "http://pve.test:8006", TokenId = "manager@pve!test", TokenSecret = "s", VerifyTls = true
            }, new HttpClient(stub) { BaseAddress = new Uri("http://pve.test:8006/api2/json/"), Timeout = Timeout.InfiniteTimeSpan },
            new EntryFailover(["http://pve.test:8006"], TimeProvider.System), (_, _) => Task.CompletedTask, NullLogger.Instance, TimeSpan.FromSeconds(5));
        var clients = Substitute.For<IProxmoxClientFactory>();
        clients.CreateReader(Arg.Any<DatacenterRecord>()).Returns(client);
        clients.CreateWriter(Arg.Any<DatacenterRecord>(), Arg.Any<AppUser>()).Returns(client);
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(HealthSettings.InactiveAccountDays).Returns(90);
        settings.GetInteger(HealthSettings.InactiveAccountLogLines).Returns(stub.Fault == "full" ? 1 : 100000);
        var audit = Substitute.For<IAuditService>();
        // SSH key never reached here: "Set up root 2FA" refuses before (right, code), the rest is covered by RootTotpIntegrationTests.
        return (new AccountTwoFactorFix(datacenters, clients, settings, audit, TimeProvider.System, null!, null!), audit, clients);
    }

    /// <summary>Fake Proxmox in the real format: <c>{ data }</c> responses, errors with the HTTP reason; syslog read according to <c>until</c> /
    /// <c>since</c>.</summary>
    private sealed class Stub : HttpMessageHandler
    {
        public string? Fault { get; init; }
        public string UsersJson { get; init; } = Users;
        public bool RootHasTfa { get; init; } = true;
        public List<string> Requests { get; } = [];
        public List<string> Writes { get; } = [];
        public List<string> Queries { get; } = [];

        /// <summary>Time zone offset of the node in seconds (GET nodes/{n}/time); null: the node does not answer this read.</summary>
        public int? NodeOffsetSeconds { get; init; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = Uri.UnescapeDataString(request.RequestUri!.AbsolutePath.Replace("/api2/json/", "", StringComparison.Ordinal));
            var query = Uri.UnescapeDataString(request.RequestUri.Query);
            lock (Requests)
            {
                Requests.Add(path);
                Queries.Add(query);
            }
            if (request.Method == HttpMethod.Put)
            {
                var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
                if (Fault == "put500")
                    return Fail(HttpStatusCode.InternalServerError, "no such user");
                Writes.Add($"PUT {path} {body}");
                return Ok("null");
            }

            return path switch
            {
                "access/users" => Ok(UsersJson),
                "access/tfa" => Ok(RootHasTfa
                    ? """[{"userid":"admin@pve","entries":[{"type":"recovery","enable":1}]},{"userid":"root@pam","entries":[{"type":"totp","enable":1}]}]"""
                    : """[{"userid":"admin@pve","entries":[{"type":"recovery","enable":1}]}]"""),
                "access/domains" => Ok("""[{"realm":"pam","type":"pam"},{"realm":"pve","type":"pve"}]"""),
                "nodes" => Ok($$"""[{"node":"n1","status":"online"},{"node":"n2","status":"{{(Fault == "offline" ? "offline" : "online")}}"}]"""),
                _ when path.EndsWith("/syslog", StringComparison.Ordinal) && Fault == "syslog403" => Fail(HttpStatusCode.Forbidden, "Permission check failed (/nodes/n1, Sys.Syslog)"),
                _ when path.EndsWith("/syslog", StringComparison.Ordinal) && query.Contains("until=", StringComparison.Ordinal) => Ok(Fault == "short" ? NoContent : Older),
                _ when path.EndsWith("/syslog", StringComparison.Ordinal) => Ok(Recent),
                _ when path.EndsWith("/time", StringComparison.Ordinal) && NodeOffsetSeconds is { } offset =>
                    Ok($$"""{"timezone":"Europe/Paris","time":1000000000,"localtime":{{1000000000 + offset}}}"""),
                _ => Fail(HttpStatusCode.NotImplemented, $"Method 'GET /{path}' not implemented")
            };
        }

        private static HttpResponseMessage Ok(string data) => new(HttpStatusCode.OK) { Content = new StringContent($$"""{"data":{{data}}}""") };

        private static HttpResponseMessage Fail(HttpStatusCode status, string reason) =>
            new(status) { Content = new StringContent($$"""{"data":null,"message":"{{reason}}\n"}"""), ReasonPhrase = reason };
    }

    private static DateTime CutoffOf(Stub stub, string key)
    {
        var query = stub.Queries.First(q => q.Contains(key + "=", StringComparison.Ordinal));
        var value = query[(query.IndexOf(key + "=", StringComparison.Ordinal) + key.Length + 1)..].Split('&')[0];
        return DateTime.ParseExact(value, "yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
    }

    [Test]
    public async Task DateDeCoupureTientCompteDuFuseauDuNoeud()
    {
        // Proxmox reads the date in the node's local time: at UTC+2, the wanted cutoff (UTC) is written 2 h later, minus 1 h of margin for the
        // daylight saving change.
        var stub = new Stub { NodeOffsetSeconds = 7200 };
        var (fix, _, _) = Build(stub);
        await fix.DiagnoseAsync(Context(Admin, "accounts"), CancellationToken.None);

        var expected = DateTime.UtcNow.AddDays(-90).AddHours(2 - 1);
        Assert.Multiple(() =>
        {
            Assert.That(Math.Abs((CutoffOf(stub, "until") - expected).TotalMinutes), Is.LessThan(5), "until à l'heure du nœud");
            Assert.That(Math.Abs((CutoffOf(stub, "since") - expected).TotalMinutes), Is.LessThan(5), "since à l'heure du nœud");
        });
    }

    [Test]
    public async Task DateDeCoupure_WhenTheNodeTimeIsUnreadable_ShouldLeaveASafetyMargin()
    {
        var stub = new Stub();
        var (fix, _, _) = Build(stub);
        await fix.DiagnoseAsync(Context(Admin, "accounts"), CancellationToken.None);

        var expected = DateTime.UtcNow.AddDays(-90).AddHours(-12);
        Assert.That(Math.Abs((CutoffOf(stub, "until") - expected).TotalMinutes), Is.LessThan(5), "sans fuseau lu : coupure reculée de 12 h, jamais plus tard");
    }

    [Test]
    public void SyslogCutoff_WhenTheOffsetIsKnownOrNot_ShouldShiftTheDate()
    {
        var utc = new DateTimeOffset(2026, 10, 3, 14, 20, 5, TimeSpan.Zero);
        Assert.Multiple(() =>
        {
            Assert.That(AccountFixRules.SyslogCutoff(utc, TimeSpan.FromHours(2)), Is.EqualTo("2026-10-03 15:20:05"));
            Assert.That(AccountFixRules.SyslogCutoff(utc, TimeSpan.FromHours(-5)), Is.EqualTo("2026-10-03 08:20:05"));
            Assert.That(AccountFixRules.SyslogCutoff(utc, null), Is.EqualTo("2026-10-03 02:20:05"));
            Assert.That(AccountFixRules.NodeOffset(Json("""{"time":100,"localtime":7300,"timezone":"Europe/Paris"}""")), Is.EqualTo(TimeSpan.FromSeconds(7200)));
            Assert.That(AccountFixRules.NodeOffset(Json("""{"time":100}""")), Is.Null);
        });
    }
}
