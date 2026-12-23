using System.Text.Json;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class ProxmoxAlertsRulesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Address_WhenAMailOrNot_ShouldAcceptOnlyAMail", Address_WhenAMailOrNot_ShouldAcceptOnlyAMail),
            ("TargetForm_WhenCreated_ShouldNameItAndSendOnlyTheAddress", TargetForm_WhenCreated_ShouldNameItAndSendOnlyTheAddress),
            ("TargetForm_WhenUpdated_ShouldKeepTheNameOutAndEnableIt", TargetForm_WhenUpdated_ShouldKeepTheNameOutAndEnableIt),
            ("MatcherForm_WhenCreated_ShouldLetEverySeverityThroughToTheTarget", MatcherForm_WhenCreated_ShouldLetEverySeverityThroughToTheTarget),
            ("State_WhenTheTargetAndItsMatcherExist_ShouldSayEnabledAndTheAddress", State_WhenTheTargetAndItsMatcherExist_ShouldSayEnabledAndTheAddress),
            ("State_WhenOnlyProxmoxDefaultsExist_ShouldSayDisabled", State_WhenOnlyProxmoxDefaultsExist_ShouldSayDisabled),
            ("State_WhenTheMatcherIsDisabled_ShouldSayDisabledButKeepTheAddress", State_WhenTheMatcherIsDisabled_ShouldSayDisabledButKeepTheAddress),
            ("DefaultAddress_WhenTheMailIntegrationHasItRecipients_ShouldTakeTheFirstValid", DefaultAddress_WhenTheMailIntegrationHasItRecipients_ShouldTakeTheFirstValid),
            ("Forms_WhenBuilt_ShouldNeverHoldAPasswordOrServer", Forms_WhenBuilt_ShouldNeverHoldAPasswordOrServer));

        void Address_WhenAMailOrNot_ShouldAcceptOnlyAMail()
        {
            Assert.That(ProxmoxAlertsRules.Address("it@example.org"), Is.Null);
            Assert.That(ProxmoxAlertsRules.Address(" it@example.org "), Is.Null);
            Assert.That(ProxmoxAlertsRules.Address(""), Is.Not.Null);
            Assert.That(ProxmoxAlertsRules.Address("it@wilco"), Is.Not.Null);
            Assert.That(ProxmoxAlertsRules.Address("a@b.example,c@d.example"), Is.Not.Null);
            Assert.That(ProxmoxAlertsRules.Address("root"), Is.Not.Null);
        }

        void TargetForm_WhenCreated_ShouldNameItAndSendOnlyTheAddress()
        {
            var form = ProxmoxAlertsRules.TargetForm(" it@example.org ", create: true).ToDictionary(p => p.Key, p => p.Value);
            Assert.That(form["name"], Is.EqualTo("wilco"));
            Assert.That(form["mailto"], Is.EqualTo("it@example.org"));
            Assert.That(form.Keys, Is.EquivalentTo(new[] { "name", "mailto", "comment" }));
        }

        void TargetForm_WhenUpdated_ShouldKeepTheNameOutAndEnableIt()
        {
            var form = ProxmoxAlertsRules.TargetForm("it@example.org", create: false).ToDictionary(p => p.Key, p => p.Value);
            Assert.That(form.ContainsKey("name"), Is.False);
            Assert.That(form["delete"], Is.EqualTo("disable"));
        }

        void MatcherForm_WhenCreated_ShouldLetEverySeverityThroughToTheTarget()
        {
            var form = ProxmoxAlertsRules.MatcherForm(create: true).ToDictionary(p => p.Key, p => p.Value);
            Assert.That((form["name"], form["target"], form["mode"]), Is.EqualTo(("wilco", "wilco", "all")));
            Assert.That(form["match-severity"]!.Split(','), Is.EquivalentTo(new[] { "info", "notice", "warning", "error", "unknown" }));
        }

        void State_WhenTheTargetAndItsMatcherExist_ShouldSayEnabledAndTheAddress()
        {
            var state = ProxmoxAlertsRules.State(
                Json("""[{"name":"mail-to-root","mailto-user":["root@pam"],"origin":"builtin"},{"name":"wilco","mailto":["it@example.org"],"origin":"user-created"}]"""),
                Json("""[{"name":"default-matcher","target":["mail-to-root"]},{"name":"wilco","target":["wilco"],"mode":"all","match-severity":["info,notice,warning,error,unknown"]}]"""));
            Assert.That(state, Is.EqualTo((true, (string?)"it@example.org")));
        }

        void State_WhenOnlyProxmoxDefaultsExist_ShouldSayDisabled()
        {
            var state = ProxmoxAlertsRules.State(Json("""[{"name":"mail-to-root","mailto-user":["root@pam"]}]"""),
                Json("""[{"name":"default-matcher","target":["mail-to-root"]}]"""));
            Assert.That(state, Is.EqualTo((false, (string?)null)));
        }

        void State_WhenTheMatcherIsDisabled_ShouldSayDisabledButKeepTheAddress()
        {
            var state = ProxmoxAlertsRules.State(Json("""[{"name":"wilco","mailto":"it@example.org"}]"""),
                Json("""[{"name":"wilco","target":"wilco","disable":1}]"""));
            Assert.That(state, Is.EqualTo((false, (string?)"it@example.org")));
        }

        void DefaultAddress_WhenTheMailIntegrationHasItRecipients_ShouldTakeTheFirstValid()
        {
            Assert.That(ProxmoxAlertsRules.DefaultAddress(["", "pas-une-adresse", "it@example.org", "b@c.example"]), Is.EqualTo("it@example.org"));
            Assert.That(ProxmoxAlertsRules.DefaultAddress(null), Is.Empty);
        }

        void Forms_WhenBuilt_ShouldNeverHoldAPasswordOrServer()
        {
            var keys = ProxmoxAlertsRules.TargetForm("it@example.org", true).Concat(ProxmoxAlertsRules.MatcherForm(true)).Select(p => p.Key).ToList();
            Assert.That(keys.Intersect(["password", "server", "username", "port", "mode-smtp"]), Is.Empty);
        }
    }

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();
}
