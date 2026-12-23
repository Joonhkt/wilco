using Entities.Models;
using Entities.Services;
using Entities.Settings;

namespace Wilco.Api.Tests.Entities;

/// <summary>RDP in the browser (pure core): availability and reason, Guacamole account, connection written and decision to write it.</summary>
[TestFixture]
public sealed class LaboGuacamoleTests
{
    private static readonly LaboSettingsDto _On = new() { DatacenterId = "dc", GuacamoleEnabled = true, GuacamoleGroup = "9" };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Block_ShouldGiveTheFirstReasonInOrder", Block_ShouldGiveTheFirstReasonInOrder),
            ("Account_ShouldFollowTheRule", Account_ShouldFollowTheRule),
            ("Connection_ShouldTargetTheVmAddressWithTheLocalAccountAndItsPassword", Connection_ShouldTargetTheVmAddressWithTheLocalAccountAndItsPassword),
            ("Reason_ShouldSayWhatToDoForEachBlock", Reason_ShouldSayWhatToDoForEachBlock),
            ("IsOurs_ShouldRequireTheNameGivenByTheApplicationAndRdp", IsOurs_ShouldRequireTheNameGivenByTheApplicationAndRdp),
            ("ConnectionName_ShouldNameTheVmItsEnvironmentAndTheStartOfItsIdentifier", ConnectionName_ShouldNameTheVmItsEnvironmentAndTheStartOfItsIdentifier),
            ("""Plan_ShouldCreateUpdateOrKeep (null, null, "172.21.30.12", LaboGuacamoleWrite.Create)""", () => Plan_ShouldCreateUpdateOrKeep(null, null, "172.21.30.12", LaboGuacamoleWrite.Create)),
            ("""Plan_ShouldCreateUpdateOrKeep ("9", "172.21.30.12", "172.21.30.12", LaboGuacamoleWrite.Keep)""", () => Plan_ShouldCreateUpdateOrKeep("9", "172.21.30.12", "172.21.30.12", LaboGuacamoleWrite.Keep)),
            ("""Plan_ShouldCreateUpdateOrKeep ("9", "172.21.30.12", "172.21.30.40", LaboGuacamoleWrite.Update)""", () => Plan_ShouldCreateUpdateOrKeep("9", "172.21.30.12", "172.21.30.40", LaboGuacamoleWrite.Update)),
            ("""Plan_ShouldCreateUpdateOrKeep ("9", null, "172.21.30.12", LaboGuacamoleWrite.Update)""", () => Plan_ShouldCreateUpdateOrKeep("9", null, "172.21.30.12", LaboGuacamoleWrite.Update)),
            ("""Plan_ShouldCreateUpdateOrKeep ("4", "172.21.30.12", "172.21.30.12", LaboGuacamoleWrite.Update)""", () => Plan_ShouldCreateUpdateOrKeep("4", "172.21.30.12", "172.21.30.12", LaboGuacamoleWrite.Update)),
            ("Plan_WhenTheKeptIdentifierIsAnotherConnection_ShouldCreateANewOne", Plan_WhenTheKeptIdentifierIsAnotherConnection_ShouldCreateANewOne),
            ("Block_WhenEverythingIsThere_ShouldLetTheOwnerOpenTheVm", Block_WhenEverythingIsThere_ShouldLetTheOwnerOpenTheVm),
            ("Block_WhenTheOptionIsOnWithoutGroup_ShouldBeDisabled", Block_WhenTheOptionIsOnWithoutGroup_ShouldBeDisabled));

        void Block_ShouldGiveTheFirstReasonInOrder()
        {
            (bool owner, bool viewAs, bool configured, bool enabled, string status, string? address, LaboRdpBlock expected)[] table =
            [
                (false, false, true, true, "running", "172.21.30.12", LaboRdpBlock.NotOwner),
                (false, true, false, false, "stopped", null, LaboRdpBlock.NotOwner),
                (true, true, true, true, "running", "172.21.30.12", LaboRdpBlock.ViewAs),
                (true, false, false, true, "running", "172.21.30.12", LaboRdpBlock.NotConfigured),
                (true, false, false, false, "stopped", null, LaboRdpBlock.NotConfigured),
                (true, false, true, false, "running", "172.21.30.12", LaboRdpBlock.Disabled),
                (true, false, true, true, "stopped", "172.21.30.12", LaboRdpBlock.VmOff),
                (true, false, true, true, "absente", null, LaboRdpBlock.VmOff),
                (true, false, true, true, "running", null, LaboRdpBlock.NoAddress),
                (true, false, true, true, "running", "169.254.12.7", LaboRdpBlock.NoAddress),
                (true, false, true, true, "running", "127.0.0.1", LaboRdpBlock.NoAddress),
                (true, false, true, true, "running", "fe80::be24:11ff:fe00:1", LaboRdpBlock.NoAddress),
            ];
            var fautes = new List<string>();
            foreach (var (owner, viewAs, configured, enabled, status, address, expected) in table)
                try { Block_ShouldGiveTheFirstReasonInOrderCas(owner, viewAs, configured, enabled, status, address, expected); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({owner}, {viewAs}, {configured}, {enabled}, {status}, {address}, {expected}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void Account_ShouldFollowTheRule()
        {
            (string rule, string? email, string? login, string? expected)[] table =
            [
                (LaboSettings.GuacamoleAccountEmail, "amartin@example.com", null, "amartin@example.com"),
                (LaboSettings.GuacamoleAccountEmail, " lea.garnier@example.com ", "lea.garnier", "lea.garnier@example.com"),
                (LaboSettings.GuacamoleAccountEmail, null, "lea.garnier", null),
                (LaboSettings.GuacamoleAccountLogin, "lea.garnier@example.com", "lgarnier", "lgarnier"),
                (LaboSettings.GuacamoleAccountLogin, "amartin@example.com", null, "amartin"),
                (LaboSettings.GuacamoleAccountLogin, "demo@local", " ", "demo"),
                (LaboSettings.GuacamoleAccountLogin, null, null, null),
                ("inconnue", "amartin@example.com", "am", "amartin@example.com"),
            ];
            var fautes = new List<string>();
            foreach (var (rule, email, login, expected) in table)
                try { Account_ShouldFollowTheRuleCas(rule, email, login, expected); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({rule}, {email}, {login}, {expected}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void Connection_ShouldTargetTheVmAddressWithTheLocalAccountAndItsPassword()
        {
            var connection = LaboGuacamole.Connection(null, "vm (env, 3f2a9c)", "9", " 172.21.30.12 ", "Administrateur", "Mot-de-passe-VM-42");

            Assert.Multiple(() =>
            {
                Assert.That(connection is
                {
                    Identifier: null, Name: "vm (env, 3f2a9c)", ParentIdentifier: "9", Hostname: "172.21.30.12", Port: 3389, Username: @".\Administrateur",
                    Password: "Mot-de-passe-VM-42", Security: "nla", IgnoreCert: true
                }, Is.True);
                Assert.That(connection.ToString(), Does.Not.Contain("Mot-de-passe-VM-42").And.Contain("***"), "jamais le mot de passe dans un log");
                Assert.That(LaboGuacamole.Connection("21", "vm", "9", "172.21.30.12", @"LABO\admin", "x") is { Identifier: "21", Username: @"LABO\admin" }, Is.True,
                    "compte déjà qualifié gardé tel quel");
            });
        }

        void Reason_ShouldSayWhatToDoForEachBlock()
        {
            Assert.Multiple(() =>
            {
                Assert.That(LaboGuacamole.Reason(LaboRdpBlock.NotOwner, "Julie Martin"), Does.Contain("Julie Martin").And.Contain("propriétaire"));
                Assert.That(LaboGuacamole.Reason(LaboRdpBlock.ViewAs), Does.Contain("Voir comme"));
                Assert.That(LaboGuacamole.Reason(LaboRdpBlock.NotConfigured), Does.Contain("Guacamole n'est pas réglé").And.Contain("administrateur"));
                Assert.That(LaboGuacamole.Reason(LaboRdpBlock.Disabled), Does.Contain("Réglages du labo"));
                Assert.That(LaboGuacamole.Reason(LaboRdpBlock.VmOff), Does.Contain("démarrez-la"));
                Assert.That(LaboGuacamole.Reason(LaboRdpBlock.NoAddress), Does.Contain("Adresse de la VM inconnue"));
                Assert.That(Enum.GetValues<LaboRdpBlock>().Select(b => LaboGuacamole.Reason(b, "X")).Distinct().Count(), Is.EqualTo(Enum.GetValues<LaboRdpBlock>().Length),
                    "un motif par cas");
            });
        }

        void IsOurs_ShouldRequireTheNameGivenByTheApplicationAndRdp()
        {
            var ours = new GuacamoleConnectionDto { Identifier = "21", Name = "vm (env, 3f2a9c)", Protocol = "rdp", ParentIdentifier = "9" };

            Assert.Multiple(() =>
            {
                Assert.That(LaboGuacamole.IsOurs(ours, "vm (env, 3f2a9c)"), Is.True);
                Assert.That(LaboGuacamole.IsOurs(ours with { ParentIdentifier = "4" }, "vm (env, 3f2a9c)"), Is.True, "groupe du labo changé : toujours la nôtre");
                Assert.That(LaboGuacamole.IsOurs(ours with { Name = "acme-app-01 (RDP)" }, "vm (env, 3f2a9c)"), Is.False, "identifiant réattribué à une autre connexion");
                Assert.That(LaboGuacamole.IsOurs(ours with { Protocol = "ssh" }, "vm (env, 3f2a9c)"), Is.False);
                Assert.That(LaboGuacamole.IsOurs(null, "vm (env, 3f2a9c)"), Is.False);
            });
        }

        void ConnectionName_ShouldNameTheVmItsEnvironmentAndTheStartOfItsIdentifier()
        {
            Assert.Multiple(() =>
            {
                Assert.That(LaboGuacamole.ConnectionName("ab-testsso-1", "test-sso", "3f2a9c0e7d6b4a1f8e2d"), Is.EqualTo("ab-testsso-1 (test-sso, 3f2a9c)"));
                Assert.That(LaboGuacamole.ConnectionName("vm", "env", "ab"), Is.EqualTo("vm (env, ab)"));
            });
        }

        void Plan_ShouldCreateUpdateOrKeep(string? existingGroup, string? storedHost, string address, LaboGuacamoleWrite expected)
        {
            var existing = existingGroup is null
                ? null
                : new GuacamoleConnectionDto { Identifier = "21", Name = "vm (env, 3f2a9c)", Protocol = "rdp", ParentIdentifier = existingGroup };

            Assert.That(LaboGuacamole.Plan(existing, "vm (env, 3f2a9c)", "9", storedHost, address), Is.EqualTo(expected));
        }

        void Plan_WhenTheKeptIdentifierIsAnotherConnection_ShouldCreateANewOne()
        {
            var foreign = new GuacamoleConnectionDto { Identifier = "21", Name = "acme-app-01 (RDP)", Protocol = "rdp", ParentIdentifier = "9" };

            Assert.That(LaboGuacamole.Plan(foreign, "vm (env, 3f2a9c)", "9", "172.21.30.12", "172.21.30.12"), Is.EqualTo(LaboGuacamoleWrite.Create));
        }

        void Block_WhenEverythingIsThere_ShouldLetTheOwnerOpenTheVm() =>
            Assert.That(LaboGuacamole.Block(true, false, true, _On, "running", "172.21.30.12"), Is.Null);

        void Block_WhenTheOptionIsOnWithoutGroup_ShouldBeDisabled() =>
            Assert.That(LaboGuacamole.Block(true, false, true, _On with { GuacamoleGroup = null }, "running", "172.21.30.12"), Is.EqualTo(LaboRdpBlock.Disabled));
    }

    private static void Block_ShouldGiveTheFirstReasonInOrderCas(bool owner, bool viewAs, bool configured, bool enabled, string status, string? address, LaboRdpBlock expected) =>
        Assert.That(LaboGuacamole.Block(owner, viewAs, configured, _On with { GuacamoleEnabled = enabled }, status, address), Is.EqualTo(expected));

    private static void Account_ShouldFollowTheRuleCas(string rule, string? email, string? login, string? expected) =>
        Assert.That(LaboGuacamole.Account(rule, email, login), Is.EqualTo(expected));
}
