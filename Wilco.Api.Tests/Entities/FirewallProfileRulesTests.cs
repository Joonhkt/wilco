using Entities.Models;
using Entities.Services;
using Entities.Validation;

namespace Wilco.Api.Tests.Entities;

/// <summary>Firewall profiles: mark, variables, combination, plan (marked rules only), guard of wilco's access, templates.</summary>
[TestFixture]
public sealed class FirewallProfileRulesTests
{
    private static FirewallProfileDto Profile(string key, string? policyIn = null, string? policyOut = null, IReadOnlyList<FirewallProfileRuleDto>? rules = null,
        IReadOnlyList<FirewallProfileVariableDto>? variables = null) =>
        new() { Key = key, Name = key, PolicyIn = policyIn, PolicyOut = policyOut, EnableFirewall = true, Rules = rules ?? [], Variables = variables ?? [] };

    private static FirewallProfileResolved Resolved(FirewallProfileDto profile, Dictionary<string, string>? values = null) =>
        FirewallProfileRules.Resolve(profile, values).Profile ?? throw new AssertionException("profil non résolu");

    private static FirewallRuleDto Existing(int pos, string? comment, string? dport = null, string? macro = "SSH") =>
        new() { Pos = pos, Type = "in", Action = "ACCEPT", Enabled = true, Macro = dport is null ? macro : null, Proto = dport is null ? null : "tcp", Dport = dport, Comment = comment };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Marker_WhenAppliedToAComment_ShouldBeReadBackAndStripped", Marker_WhenAppliedToAComment_ShouldBeReadBackAndStripped),
            ("Slug_WhenNameHasAccentsAndIsTaken_ShouldSuffix", Slug_WhenNameHasAccentsAndIsTaken_ShouldSuffix),
            ("Resolve_WhenVariablesAreAnswered_ShouldFillPortsAndSource", Resolve_WhenVariablesAreAnswered_ShouldFillPortsAndSource),
            ("Resolve_WhenRequiredAnswerIsMissing_ShouldRefuse", Resolve_WhenRequiredAnswerIsMissing_ShouldRefuse),
            ("Resolve_WhenOptionalAddressIsEmpty_ShouldLeaveAllSources", Resolve_WhenOptionalAddressIsEmpty_ShouldLeaveAllSources),
            ("Conflict_WhenTwoProfilesSetOutboundDifferently_ShouldRefuse", Conflict_WhenTwoProfilesSetOutboundDifferently_ShouldRefuse),
            ("Plan_WhenHandRulesExist_ShouldNeverTouchThem", Plan_WhenHandRulesExist_ShouldNeverTouchThem),
            ("Plan_WhenRulesAreAlreadyInPlace_ShouldWriteNothing", Plan_WhenRulesAreAlreadyInPlace_ShouldWriteNothing),
            ("Plan_WhenAnotherProfileIsOnTheTarget_ShouldKeepItsRules", Plan_WhenAnotherProfileIsOnTheTarget_ShouldKeepItsRules),
            ("Warnings_WhenSshIsOpenToAll_ShouldWarn", Warnings_WhenSshIsOpenToAll_ShouldWarn),
            ("Lockout_WhenAProfileWouldDropWilcoOnANode_ShouldRefuse", Lockout_WhenAProfileWouldDropWilcoOnANode_ShouldRefuse),
            ("Builtins_ShouldBeNineValidProfilesWithOnlyTheirOwnPorts", Builtins_ShouldBeNineValidProfilesWithOnlyTheirOwnPorts),
            ("Validator_WhenAVariableIsUndeclaredOrMisplaced_ShouldRefuse", Validator_WhenAVariableIsUndeclaredOrMisplaced_ShouldRefuse));

        void Marker_WhenAppliedToAComment_ShouldBeReadBackAndStripped() => Assert.Multiple(() =>
        {
            var comment = FirewallProfileRules.MarkedComment("site-web", "HTTPS");
            Assert.That(comment, Is.EqualTo("[wilco-profil:site-web] HTTPS"));
            Assert.That(FirewallProfileRules.KeyOf(comment), Is.EqualTo("site-web"));
            Assert.That(FirewallProfileRules.Strip(comment), Is.EqualTo("HTTPS"));
            Assert.That(FirewallProfileRules.KeyOf("règle à la main [wilco-profil:x]"), Is.Null, "marque seulement en tête");
            Assert.That(FirewallProfileRules.Strip(FirewallProfileRules.Marker("a")), Is.Null);
        });

        void Slug_WhenNameHasAccentsAndIsTaken_ShouldSuffix() => Assert.Multiple(() =>
        {
            Assert.That(FirewallProfileRules.Slug("Base de données", []), Is.EqualTo("base-de-donnees"));
            Assert.That(FirewallProfileRules.Slug("Site web", ["site-web", "site-web-2"]), Is.EqualTo("site-web-3"));
            Assert.That(FirewallProfileRules.Slug("***", []), Is.EqualTo("profil"));
        });

        void Resolve_WhenVariablesAreAnswered_ShouldFillPortsAndSource()
        {
            var profile = Profile("app", rules: [new() { Proto = "tcp", Dport = "{ports}", Source = "{source}", Comment = "app" }],
                variables: [new() { Name = "ports", Label = "Ports", Required = true }, new() { Name = "source", Label = "Source", Kind = FirewallProfileVariableKinds.Address }]);
            var resolved = Resolved(profile, new() { ["ports"] = "8080,8443", ["source"] = "10.0.100.0/16" });
            Assert.Multiple(() =>
            {
                Assert.That(resolved.Rules[0].Dport, Is.EqualTo("8080,8443"));
                Assert.That(resolved.Rules[0].Source, Is.EqualTo("10.0.100.0/16"));
                Assert.That(resolved.Rules[0].Comment, Is.EqualTo("[wilco-profil:app] app"));
            });
        }

        void Resolve_WhenRequiredAnswerIsMissing_ShouldRefuse()
        {
            var rdp = FirewallProfileRules.Builtins().Single(b => b.Key == "bureau-a-distance");
            var (profile, error) = FirewallProfileRules.Resolve(rdp, null);
            Assert.Multiple(() =>
            {
                Assert.That(profile, Is.Null);
                Assert.That(error, Does.Contain(rdp.Variables[0].Label));
                Assert.That(FirewallProfileRules.Resolve(rdp, new Dictionary<string, string> { ["source"] = "10.0.0.0/8" }).Error, Is.Null);
            });
        }

        void Resolve_WhenOptionalAddressIsEmpty_ShouldLeaveAllSources()
        {
            var ssh = Resolved(FirewallProfileRules.Builtins().Single(b => b.Key == "ssh-seul"));
            Assert.That(ssh.Rules.Single(r => r.Macro == "SSH").Source, Is.Null);
        }

        void Conflict_WhenTwoProfilesSetOutboundDifferently_ShouldRefuse()
        {
            var builtins = FirewallProfileRules.Builtins();
            var free = Resolved(builtins.Single(b => b.Key == "sortie-libre"));
            var minimal = Resolved(builtins.Single(b => b.Key == "sortie-minimale"));
            var web = Resolved(builtins.Single(b => b.Key == "site-web"));
            var ssh = Resolved(builtins.Single(b => b.Key == "ssh-seul"));
            Assert.Multiple(() =>
            {
                Assert.That(FirewallProfileRules.Conflict([free, minimal]), Is.Not.Null);
                Assert.That(FirewallProfileRules.Conflict([web, minimal]), Is.Null, "une entrée et une sortie se combinent");
                Assert.That(FirewallProfileRules.Conflict([web, ssh]), Is.Null, "même politique d'entrée");
                Assert.That(FirewallProfileRules.Conflict([web, web]), Is.Not.Null, "deux fois le même");
                Assert.That(FirewallProfileRules.PolicyOut([web, minimal]), Is.EqualTo("DROP"));
            });
        }

        void Plan_WhenHandRulesExist_ShouldNeverTouchThem()
        {
            var web = Resolved(FirewallProfileRules.Builtins().Single(b => b.Key == "site-web"));
            IReadOnlyList<FirewallRuleDto> current =
            [
                Existing(0, "à la main", dport: "9000"),
                Existing(1, "[wilco-profil:site-web] HTTP", macro: "HTTP"),
                Existing(2, "ancienne règle du profil [wilco-profil:x]", dport: "25")
            ];
            var plan = FirewallProfileRules.Plan(current, [web]);
            Assert.Multiple(() =>
            {
                Assert.That(plan.Deletes, Is.EqualTo(new[] { 1 }), "seule la règle marquée du profil est retirée");
                Assert.That(plan.Adds, Has.Count.EqualTo(web.Rules.Count));
                Assert.That(plan.Result.Count(r => r.Comment == "à la main"), Is.EqualTo(1));
                Assert.That(plan.Result.Skip(web.Rules.Count).Select(r => r.Dport), Is.EqualTo(new[] { "9000", "25" }), "les autres gardent leur ordre");
                Assert.That(plan.Lines.Count(l => l.State == FirewallProfileLineState.Kept), Is.EqualTo(2));
                Assert.That(plan.Lines.Count(l => l.State == FirewallProfileLineState.Same), Is.EqualTo(1), "HTTP déjà posé");
            });
        }

        void Plan_WhenRulesAreAlreadyInPlace_ShouldWriteNothing()
        {
            var web = Resolved(FirewallProfileRules.Builtins().Single(b => b.Key == "site-web"));
            var first = FirewallProfileRules.Plan([Existing(0, "à la main", dport: "9000")], [web]);
            var again = FirewallProfileRules.Plan(first.Result, [web]);
            Assert.Multiple(() =>
            {
                Assert.That(first.RulesUnchanged, Is.False);
                Assert.That(again.RulesUnchanged, Is.True);
                Assert.That(again.Lines.All(l => l.State is FirewallProfileLineState.Same or FirewallProfileLineState.Kept), Is.True);
            });
        }

        void Plan_WhenAnotherProfileIsOnTheTarget_ShouldKeepItsRules()
        {
            var builtins = FirewallProfileRules.Builtins();
            var web = Resolved(builtins.Single(b => b.Key == "site-web"));
            var minimal = Resolved(builtins.Single(b => b.Key == "sortie-minimale"));
            var both = FirewallProfileRules.Plan([], [web, minimal]).Result;
            var plan = FirewallProfileRules.Plan(both, [minimal]);
            Assert.Multiple(() =>
            {
                Assert.That(plan.RulesUnchanged, Is.False, "les règles de sortie ne sont plus en tête");
                Assert.That(plan.Deletes, Has.Count.EqualTo(minimal.Rules.Count));
                Assert.That(plan.Result.Count(r => FirewallProfileRules.KeyOf(r.Comment) == "site-web"), Is.EqualTo(web.Rules.Count));
            });
        }

        void Warnings_WhenSshIsOpenToAll_ShouldWarn()
        {
            var ssh = FirewallProfileRules.Builtins().Single(b => b.Key == "ssh-seul");
            Assert.Multiple(() =>
            {
                Assert.That(FirewallProfileRules.Warnings(FirewallProfileRules.Plan([], [Resolved(ssh)])), Has.Count.EqualTo(1));
                Assert.That(FirewallProfileRules.Warnings(FirewallProfileRules.Plan([], [Resolved(ssh, new() { ["admin"] = "10.9.0.0/24" })])), Is.Empty);
            });
        }

        // Guard of wilco's access (PO: never a rule that cuts 8006/22): a node's plan evaluated by ClusterFirewallRules.Lockout.
        void Lockout_WhenAProfileWouldDropWilcoOnANode_ShouldRefuse()
        {
            var deny = Resolved(Profile("deny", rules: [new() { Action = "DROP", Proto = "tcp", Dport = "8006" }]));
            var web = Resolved(FirewallProfileRules.Builtins().Single(b => b.Key == "site-web"), new() { ["admin"] = "10.9.0.0/24" });
            var cluster = new FirewallState(true, "DROP", [new FirewallRuleDto { Type = "in", Action = "ACCEPT", Enabled = true, Source = "10.9.0.5", Proto = "tcp", Dport = "8006,22" }],
                [], [], new Dictionary<string, IReadOnlyList<FirewallRuleDto>>());
            FirewallState After(FirewallProfileResolved p) => cluster with { Rules = [.. FirewallProfileRules.Plan([], [p]).Result, .. cluster.Rules] };
            Assert.Multiple(() =>
            {
                Assert.That(ClusterFirewallRules.Lockout(cluster, After(deny), "10.9.0.5"), Is.Not.Null);
                Assert.That(ClusterFirewallRules.Lockout(cluster, After(web), "10.9.0.5"), Is.Null);
            });
        }

        void Builtins_ShouldBeNineValidProfilesWithOnlyTheirOwnPorts()
        {
            var builtins = FirewallProfileRules.Builtins();
            Assert.Multiple(() =>
            {
                Assert.That(builtins, Has.Count.EqualTo(9));
                foreach (var b in builtins)
                {
                    var request = new FirewallProfileRequest
                    {
                        Name = b.Name, Description = b.Description, PolicyIn = b.PolicyIn, PolicyOut = b.PolicyOut, EnableFirewall = b.EnableFirewall, Rules = b.Rules,
                        Variables = b.Variables
                    };
                    Assert.That(FirewallProfileValidator.Profile(request), Is.Null, b.Key);
                }

                Assert.That(builtins.Single(b => b.Key == "serveur-application").Variables.Single(v => v.Name == "ports").Default, Is.EqualTo("8080,8443"));
                Assert.That(builtins.Single(b => b.Key == "bureau-a-distance").Variables.Single(v => v.Name == "source").Required, Is.True);
                Assert.That(builtins.Single(b => b.Key == "base-de-donnees").Variables.Single(v => v.Name == "source").Required, Is.True);
                // Application and Database only set the requested ports (SSH and ping: their own profiles).
                foreach (var key in new[] { "application", "base-de-donnees" })
                    Assert.That(builtins.Single(b => b.Key == key).Rules.Select(r => r.Dport), Is.EqualTo(new[] { "{ports}" }), key);
                Assert.That(builtins.Single(b => b.Key == "ping").Rules.Select(r => r.Macro), Is.EqualTo(new[] { "Ping" }));
                Assert.That(builtins.Single(b => b.Key == "ping").PolicyIn, Is.Null, "se combine avec un autre profil");
                Assert.That(Resolved(builtins.Single(b => b.Key == "sortie-minimale")).Rules.Select(r => r.Macro), Is.EqualTo(new[] { "DNS", "NTP", "HTTPS", "HTTP", "Ping" }));
            });
        }

        void Validator_WhenAVariableIsUndeclaredOrMisplaced_ShouldRefuse() => Assert.Multiple(() =>
        {
            var undeclared = new FirewallProfileRequest { Name = "x", Rules = [new() { Proto = "tcp", Dport = "{ports}" }] };
            Assert.That(FirewallProfileValidator.Profile(undeclared), Does.Contain("{ports}"));
            var misplaced = undeclared with { Variables = [new() { Name = "ports", Label = "Adresse", Kind = FirewallProfileVariableKinds.Address }] };
            Assert.That(FirewallProfileValidator.Profile(misplaced), Is.Not.Null);
            var ok = undeclared with { Variables = [new() { Name = "ports", Label = "Ports" }] };
            Assert.That(FirewallProfileValidator.Profile(ok), Is.Null);
            Assert.That(FirewallProfileValidator.Profile(new FirewallProfileRequest { Name = "vide" }), Is.Not.Null, "ni règle ni politique");
        });
    }
}
