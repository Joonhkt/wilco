using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Name retyped to confirm: a single rule on screen, in the API and for Claude Code.</summary>
[TestFixture]
public sealed class ConfirmNameRulesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("""Matches_WhenANameIsTyped_ShouldIgnoreCaseAndSurroundingSpaces (" a-garder ", true)""", () => Matches_WhenANameIsTyped_ShouldIgnoreCaseAndSurroundingSpaces(" a-garder ", true)),
            ("""Matches_WhenANameIsTyped_ShouldIgnoreCaseAndSurroundingSpaces ("A-GARDER", true)""", () => Matches_WhenANameIsTyped_ShouldIgnoreCaseAndSurroundingSpaces("A-GARDER", true)),
            ("""Matches_WhenANameIsTyped_ShouldIgnoreCaseAndSurroundingSpaces ("a-jeter", false)""", () => Matches_WhenANameIsTyped_ShouldIgnoreCaseAndSurroundingSpaces("a-jeter", false)),
            ("""Matches_WhenANameIsTyped_ShouldIgnoreCaseAndSurroundingSpaces ("", false)""", () => Matches_WhenANameIsTyped_ShouldIgnoreCaseAndSurroundingSpaces("", false)),
            ("Matches_WhenANameIsTyped_ShouldIgnoreCaseAndSurroundingSpaces (null, false)", () => Matches_WhenANameIsTyped_ShouldIgnoreCaseAndSurroundingSpaces(null, false)),
            ("""MatchesGuest_WhenTheVmIdIsTyped_ShouldAcceptIt ("WEB-01", true)""", () => MatchesGuest_WhenTheVmIdIsTyped_ShouldAcceptIt("WEB-01", true)),
            ("""MatchesGuest_WhenTheVmIdIsTyped_ShouldAcceptIt (" 101 ", true)""", () => MatchesGuest_WhenTheVmIdIsTyped_ShouldAcceptIt(" 101 ", true)),
            ("""MatchesGuest_WhenTheVmIdIsTyped_ShouldAcceptIt ("1010", false)""", () => MatchesGuest_WhenTheVmIdIsTyped_ShouldAcceptIt("1010", false)),
            ("EveryRetypeRule_WhenTheCaseDiffers_ShouldAnswerLikeTheSharedRule", EveryRetypeRule_WhenTheCaseDiffers_ShouldAnswerLikeTheSharedRule));

        void Matches_WhenANameIsTyped_ShouldIgnoreCaseAndSurroundingSpaces(string? typed, bool expected) =>
            Assert.That(ConfirmNameRules.Matches(typed, "a-garder"), Is.EqualTo(expected));

        void MatchesGuest_WhenTheVmIdIsTyped_ShouldAcceptIt(string typed, bool expected) =>
            Assert.That(ConfirmNameRules.MatchesGuest(typed, "web-01", 101), Is.EqualTo(expected));

        // The dialog button and the API said two different things about "NUIT-P" for "nuit-p"; each pure deletion
        // rule (partner, VM, snapshot, node, SDN, Ceph disk) answers like the common rule, with its spaces and case.
        void EveryRetypeRule_WhenTheCaseDiffers_ShouldAnswerLikeTheSharedRule()
        {
            foreach (var typed in new[] { "nuit-p", "NUIT-P", "  Nuit-P ", "nuit", "", "  " })
            {
                var expected = ConfirmNameRules.Matches(typed, "nuit-p");
                Assert.Multiple(() =>
                {
                    Assert.That(ClientPartnerRules.DeleteConfirmed("nuit-p", typed), Is.EqualTo(expected), $"partenaire « {typed} »");
                    Assert.That(GuestDeleteRules.Confirmed(typed, ["nuit-p"]), Is.EqualTo(expected), $"VM « {typed} »");
                    Assert.That(SnapshotLastRules.Confirmed(typed, ["nuit-p"], SnapshotLastAction.Rollback), Is.EqualTo(expected), $"snapshot « {typed} »");
                    Assert.That(NodeRemovalRules.IsConfirmed(typed, "nuit-p"), Is.EqualTo(expected), $"nœud « {typed} »");
                    Assert.That(SdnRules.IsConfirmed(typed, "nuit-p"), Is.EqualTo(expected), $"SDN « {typed} »");
                });
            }

            Assert.Multiple(() =>
            {
                Assert.That(ClientPartnerRules.DeleteConfirmed("nuit-p", "NUIT-P"), Is.True, "la casse ne bloque plus");
                Assert.That(ClientPartnerRules.DeleteConfirmed("nuit-p", "nuit"), Is.False);
                Assert.That(CephOrphanRules.IsConfirmed("SDD", "/dev/sdd"), Is.True);
            });
        }
    }
}
