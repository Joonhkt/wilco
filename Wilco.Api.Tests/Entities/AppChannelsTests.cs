using Entities.Models;
using Entities.Services;
using Entities.Settings;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class AppChannelsTests
{
    private static readonly AppChannel _Stable = new("Stable", "gray", 1);
    private static readonly AppChannel _Beta = new("Bêta", "orange", 2);
    /// <summary>The demo's two channels: the base project has none.</summary>
    private const string StandardText = "Stable:gray:1;Bêta:orange:2";

    /// <summary>A third channel after Beta, for rules that need a middle channel.</summary>
    private const string ThreeText = StandardText + ";Alpha:violet:3";

    internal static readonly AppChannels Standard = AppChannels.Parse(StandardText);

    private static readonly AppChannels _Channels = Standard;

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Of_WhenVersionGiven_ShouldFollowTheMajorOfEachChannel", Of_WhenVersionGiven_ShouldFollowTheMajorOfEachChannel),
            ("CatalogError_WhenListGiven_ShouldRefuseUnreadableOrRepeatedChannels", CatalogError_WhenListGiven_ShouldRefuseUnreadableOrRepeatedChannels),
            ("Passes_WhenFilterKeyGiven_ShouldKeepItsVersions", Passes_WhenFilterKeyGiven_ShouldKeepItsVersions),
            ("IsOlderMajor_WhenTargetGiven_ShouldOnlyFlagALowerMajor", IsOlderMajor_WhenTargetGiven_ShouldOnlyFlagALowerMajor),
            ("LatestFor_WhenClientHasAChannel_ShouldStayInIt", LatestFor_WhenClientHasAChannel_ShouldStayInIt),
            ("Label_WhenChannelGiven_ShouldBeItsNameAndCssItsColor", Label_WhenChannelGiven_ShouldBeItsNameAndCssItsColor),
            ("Version_WhenClientIsBehindInItsChannel_ShouldProposeItsLatestAndListEachChannel", Version_WhenClientIsBehindInItsChannel_ShouldProposeItsLatestAndListEachChannel),
            ("Of_WhenListIsReorderedOrHasAGap_ShouldStillFollowTheMajors", Of_WhenListIsReorderedOrHasAGap_ShouldStillFollowTheMajors),
            ("Move_WhenUpOrDown_ShouldSwapWithItsNeighbourOnlyInsideTheList", Move_WhenUpOrDown_ShouldSwapWithItsNeighbourOnlyInsideTheList),
            ("Upward_WhenClientIsInAMiddleChannel_ShouldOnlyOfferHigherMajors", Upward_WhenClientIsInAMiddleChannel_ShouldOnlyOfferHigherMajors),
            ("From_WhenValuesGivenOrAbsent_ShouldReadThemOrTheDefault", From_WhenValuesGivenOrAbsent_ShouldReadThemOrTheDefault),
            ("Format_WhenChannelsGiven_ShouldReadBackTheSame", Format_WhenChannelsGiven_ShouldReadBackTheSame),
            ("CatalogError_WhenTooManyChannels_ShouldRefuseTheList", CatalogError_WhenTooManyChannels_ShouldRefuseTheList),
            ("Drafts_WhenJoined_ShouldKeepEvenAnUnfinishedLine", Drafts_WhenJoined_ShouldKeepEvenAnUnfinishedLine),
            ("LatestFor_WhenClientHasNoChannel_ShouldTakeTheProposedThenTheHighest", LatestFor_WhenClientHasNoChannel_ShouldTakeTheProposedThenTheHighest),
            ("Next_WhenAdded_ShouldTakeTheNextMajorAndAFreeColor", Next_WhenAdded_ShouldTakeTheNextMajorAndAFreeColor),
            ("Keep_WhenChannelGivenOrNone_ShouldKeepItsChoicesOrAll", Keep_WhenChannelGivenOrNone_ShouldKeepItsChoicesOrAll),
            ("LatestByChannel_WhenVersionsGiven_ShouldKeepTheHighestOfEachChannelInOrder", LatestByChannel_WhenVersionsGiven_ShouldKeepTheHighestOfEachChannelInOrder),
            ("Colors_WhenListed_ShouldEachHaveAThemeTokenInLightAndDark", Colors_WhenListed_ShouldEachHaveAThemeTokenInLightAndDark),
            ("LatestByChannel_WhenListHasMoreChannels_ShouldGiveOneVersionForEach", LatestByChannel_WhenListHasMoreChannels_ShouldGiveOneVersionForEach),
            ("Default_WhenRead_ShouldHaveNoChannel", Default_WhenRead_ShouldHaveNoChannel),
            ("CatalogError_WhenTwoNamesGiveTheSameKey_ShouldRefuse", CatalogError_WhenTwoNamesGiveTheSameKey_ShouldRefuse),
            ("Parse_WhenEntriesAreUnreadableOrRepeated_ShouldSkipThem", Parse_WhenEntriesAreUnreadableOrRepeated_ShouldSkipThem),
            ("LatestByChannel_WhenProposedGiven_ShouldPreferItForItsChannelOnly", LatestByChannel_WhenProposedGiven_ShouldPreferItForItsChannelOnly),
            ("Count_WhenVersionsGiven_ShouldCountEachChannelZeroIncluded", Count_WhenVersionsGiven_ShouldCountEachChannelZeroIncluded),
            ("Version_WhenLaboKnowsANewerVersionOfTheChannel_ShouldProposeIt", Version_WhenLaboKnowsANewerVersionOfTheChannel_ShouldProposeIt),
            ("Key_WhenChannelNamed_ShouldBeAnAddressFriendlySlug", Key_WhenChannelNamed_ShouldBeAnAddressFriendlySlug));

        void Of_WhenVersionGiven_ShouldFollowTheMajorOfEachChannel()
        {
            var faults = new List<string>();
            (string? Version, string? Expected)[] table =
            [
                ("1.2.0", "Stable"),
                ("0.9", "Stable"),
                ("v1.0", "Stable"),
                ("2.2.0", "Bêta"),
                ("3.0.1", null),
                ("5.3.0", null),
                ("", null),
                (null, null),
                ("abc", null),
            ];

            foreach (var (version, expected) in table)
            {
                var name = _Channels.Of(version)?.Name;
                if (name != expected)
                    faults.Add($"« {version} » : attendu {expected ?? "aucun"}, obtenu {name ?? "aucun"}");
            }

            Assert.That(faults, Is.Empty, string.Join("\n", faults));
        }

        void CatalogError_WhenListGiven_ShouldRefuseUnreadableOrRepeatedChannels()
        {
            var faults = new List<string>();
            (string Text, bool Error)[] table =
            [
                ("Stable:gray:1;Bêta:orange:2", false),
                ("", false),
                ("Stable:gray:1;stable:blue:2", true),
                ("Stable:gray:1;Bêta:blue:1", true),
                ("Stable:brown:1", true),
                ("Stable:gray:0", true),
                ("Stable:gray:1000", true),
                (":gray:1", true),
                ("Stable:gray", true),
                ("Un nom beaucoup trop long pour un canal:gray:1", true),
            ];

            foreach (var (text, error) in table)
            {
                if ((AppChannels.CatalogError(text) is not null) != error)
                    faults.Add($"« {text} » : {(error ? "devrait être refusée" : "devrait être acceptée")}");
            }

            Assert.That(faults, Is.Empty, string.Join("\n", faults));
        }

        void Passes_WhenFilterKeyGiven_ShouldKeepItsVersions()
        {
            var faults = new List<string>();
            (string? Version, string? Key, bool Expected)[] table =
            [
                ("2.2.0", null, true),
                ("2.2.0", "beta", true),
                ("1.2.0", "beta", false),
                ("3.0.0", AppChannels.NoChannelKey, true),
                (null, AppChannels.NoChannelKey, false),
                (null, AppChannels.NoVersionKey, true),
                ("1.2.0", AppChannels.NoVersionKey, false),
                ("1.2.0", "inconnu", true),
            ];

            foreach (var (version, key, expected) in table)
            {
                if (_Channels.Passes(version, key) != expected)
                    faults.Add($"{version} / {key} : attendu {expected}");
            }

            Assert.That(faults, Is.Empty, string.Join("\n", faults));
        }

        void IsOlderMajor_WhenTargetGiven_ShouldOnlyFlagALowerMajor()
        {
            var faults = new List<string>();
            (string? Installed, string? Target, bool Expected)[] table =
            [
                ("2.2.0", "1.2.0", true),
                ("2.2.0", "2.1.0", false),
                ("2.2.0", "3.0.3", false),
                (null, "1.2.0", false),
                ("2.2.0", "abc", false),
            ];

            foreach (var (installed, target, expected) in table)
            {
                if (AppChannels.IsOlderMajor(installed, target) != expected)
                    faults.Add($"{installed} -> {target} : attendu {expected}");
            }

            Assert.That(faults, Is.Empty, string.Join("\n", faults));
        }

        void LatestFor_WhenClientHasAChannel_ShouldStayInIt()
        {
            string?[] known = ["1.2.0", "2.3.0", "3.0.1"];

            Assert.Multiple(() =>
            {
                Assert.That(_Channels.LatestFor("2.2.0", null, known), Is.EqualTo("2.3.0"));
                Assert.That(_Channels.LatestFor("1.0.7", "1.3.0", known), Is.EqualTo("1.3.0"));
                // Version suggested from another channel: never for this client.
                Assert.That(_Channels.LatestFor("1.0.7", "2.4.0", known), Is.EqualTo("1.2.0"));
                // Installed version higher than the others in the registry: it stays the latest.
                Assert.That(_Channels.LatestFor("2.5.0", null, known), Is.EqualTo("2.5.0"));
            });
        }

        void Label_WhenChannelGiven_ShouldBeItsNameAndCssItsColor()
        {
            Assert.Multiple(() =>
            {
                Assert.That(AppChannels.Label(_Beta), Is.EqualTo("Bêta"));
                Assert.That(AppChannels.Label(null), Is.Null);
                Assert.That(Standard.All.Select(c => AppChannels.Css(c)), Is.EqualTo(new[] { "gray", "orange" }));
                Assert.That(AppChannels.Css(new AppChannel("X", "brown", 1)), Is.EqualTo("gray"), "couleur hors palette : gris");
                Assert.That(AppChannels.IsVersionParameter("version_cible"), Is.True);
                Assert.That(AppChannels.IsVersionParameter("taille"), Is.False);
            });
        }

        void Version_WhenClientIsBehindInItsChannel_ShouldProposeItsLatestAndListEachChannel()
        {
            var version = _Channels.Version("2.2.0", null, ["1.2.0", "2.3.0", "2.2.0"]);

            Assert.Multiple(() =>
            {
                Assert.That(version.Channel, Is.EqualTo(_Beta));
                Assert.That(version.Latest, Is.EqualTo("2.3.0"));
                Assert.That(version.UpdateAvailable, Is.True);
                Assert.That(version.Level, Is.EqualTo(ClientCheckLevel.Warning));
                Assert.That(version.Channels.Select(c => c.Version), Is.EqualTo(new[] { "1.2.0", "2.3.0" }));
            });
        }

        void Of_WhenListIsReorderedOrHasAGap_ShouldStillFollowTheMajors()
        {
            var channels = AppChannels.Parse("Alpha:orange:3;Avant-première:violet:4;Stable:gray:1");

            Assert.Multiple(() =>
            {
                Assert.That(channels.Of("4.1.0")?.Name, Is.EqualTo("Avant-première"));
                Assert.That(channels.Of("0.9")?.Name, Is.EqualTo("Stable"), "plus ancienne : la plus petite majeure, où qu'elle soit dans la liste");
                Assert.That(channels.Of("2.2.0"), Is.Null, "majeure retirée : sans canal");
                Assert.That(AppChannels.Parse("").Of("1.2.0"), Is.Null, "aucun canal");
            });
        }

        void Move_WhenUpOrDown_ShouldSwapWithItsNeighbourOnlyInsideTheList()
        {
            var drafts = AppChannels.Drafts(ThreeText);

            Assert.Multiple(() =>
            {
                Assert.That(AppChannels.Move(drafts, 2, -1).Select(d => d.Name), Is.EqualTo(new[] { "Stable", "Alpha", "Bêta" }));
                Assert.That(AppChannels.Move(drafts, 0, 1).Select(d => d.Name), Is.EqualTo(new[] { "Bêta", "Stable", "Alpha" }));
                Assert.That(AppChannels.Move(drafts, 0, -1), Is.SameAs(drafts));
                Assert.That(AppChannels.Move(drafts, 2, 1), Is.SameAs(drafts));
            });
        }

        void Upward_WhenClientIsInAMiddleChannel_ShouldOnlyOfferHigherMajors()
        {
            var three = AppChannels.Parse(ThreeText);
            var beta = three.Version("2.2.0", null, ["1.2.0", "2.2.0", "3.0.3"]);
            var alpha = three.Version("3.0.3", null, ["1.2.0", "2.2.0", "3.0.3"]);

            Assert.Multiple(() =>
            {
                Assert.That(AppChannels.Upward(beta).Select(c => c.Version), Is.EqualTo(new[] { "3.0.3" }), "jamais Stable 1.2.0 pour un 2.x");
                Assert.That(AppChannels.Upward(alpha), Is.Empty);
                Assert.That(AppChannels.Upward(three.Version("abc", null, ["1.2.0"])), Is.Empty);
            });
        }

        void From_WhenValuesGivenOrAbsent_ShouldReadThemOrTheDefault()
        {
            var values = new Dictionary<string, string> { [ClientsSettings.Channels.Key] = "Avant-première:green:10" };

            Assert.Multiple(() =>
            {
                Assert.That(AppChannels.From(values).All, Is.EqualTo(new[] { new AppChannel("Avant-première", "green", 10) }));
                Assert.That(AppChannels.From(null).All, Is.EqualTo(AppChannels.Default.All));
                Assert.That(AppChannels.From(new Dictionary<string, string>()).All, Is.Empty);
            });
        }

        void Format_WhenChannelsGiven_ShouldReadBackTheSame()
        {
            var text = AppChannels.Format([_Stable, _Beta]);

            Assert.Multiple(() =>
            {
                Assert.That(text, Is.EqualTo("Stable:gray:1;Bêta:orange:2"));
                Assert.That(AppChannels.Parse(text).All, Is.EqualTo(new[] { _Stable, _Beta }));
                Assert.That(AppChannels.Format(Standard.All), Is.EqualTo(StandardText));
            });
        }

        void CatalogError_WhenTooManyChannels_ShouldRefuseTheList()
        {
            var text = string.Join(';', Enumerable.Range(1, AppChannels.MaxChannels + 1).Select(i => $"C{i}:gray:{i}"));

            Assert.Multiple(() =>
            {
                Assert.That(AppChannels.CatalogError(text), Is.Not.Null);
                Assert.That(SettingRules.Validate(ClientsSettings.Channels, text), Is.Not.Null, "la page et l'API refusent la même liste");
                Assert.That(SettingRules.Validate(ClientsSettings.Channels, StandardText), Is.Null);
            });
        }

        void Drafts_WhenJoined_ShouldKeepEvenAnUnfinishedLine()
        {
            var drafts = AppChannels.Drafts("Stable:gray:1;:blue:");

            Assert.Multiple(() =>
            {
                Assert.That(drafts, Is.EqualTo(new[] { new AppChannelDraft("Stable", "gray", "1"), new AppChannelDraft("", "blue", "") }));
                Assert.That(AppChannels.Join(drafts), Is.EqualTo("Stable:gray:1;:blue:"));
                Assert.That(AppChannels.CatalogError(AppChannels.Join(drafts)), Is.Not.Null, "ligne sans nom : l'erreur s'affiche");
            });
        }

        void LatestFor_WhenClientHasNoChannel_ShouldTakeTheProposedThenTheHighest()
        {
            Assert.Multiple(() =>
            {
                Assert.That(_Channels.LatestFor("5.3.0", "5.3.1", ["5.2.0"]), Is.EqualTo("5.3.1"));
                Assert.That(_Channels.LatestFor(null, null, ["5.2.0", "5.3.0"]), Is.EqualTo("5.3.0"));
                // Channel removed: the client remains readable, without a channel.
                Assert.That(AppChannels.Parse("Stable:gray:1").Version("2.2.0", null, ["2.3.0"]).Channel, Is.Null);
            });
        }

        void Next_WhenAdded_ShouldTakeTheNextMajorAndAFreeColor()
        {
            var next = AppChannels.Next(AppChannels.Drafts(StandardText), major => $"Canal {major}");

            Assert.Multiple(() =>
            {
                Assert.That(next, Is.EqualTo(new AppChannelDraft("Canal 3", "blue", "3")));
                Assert.That(AppChannels.Next([], major => $"Canal {major}"), Is.EqualTo(new AppChannelDraft("Canal 1", "gray", "1")));
            });
        }

        void Keep_WhenChannelGivenOrNone_ShouldKeepItsChoicesOrAll()
        {
            IReadOnlyList<ClientParameterChoice> choices = [Choice("1.2.0"), Choice("2.2.0"), Choice("3.0.1")];

            Assert.Multiple(() =>
            {
                Assert.That(_Channels.Keep(choices, _Beta).Select(c => c.Value), Is.EqualTo(new[] { "2.2.0" }));
                Assert.That(_Channels.Keep(choices, null), Has.Count.EqualTo(3));
            });
        }

        void LatestByChannel_WhenVersionsGiven_ShouldKeepTheHighestOfEachChannelInOrder()
        {
            var latest = _Channels.LatestByChannel(["3.0.1", "1.1.4", "1.2.0", "2.2.0", "2.10.0", null, " ", "12.0.0"]);

            Assert.That(latest, Is.EqualTo(new[] { new AppChannelVersion(_Stable, "1.2.0"), new AppChannelVersion(_Beta, "2.10.0") }));
        }

        void Colors_WhenListed_ShouldEachHaveAThemeTokenInLightAndDark()
        {
            var css = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "wwwroot", "css", "proxmox.css"));
            var theme = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "wwwroot", "css", "theme.css"));

            Assert.That(AppChannels.Colors.Where(c => !theme.Contains($"--channel-{c}-bg:", StringComparison.Ordinal)
                                                          || !theme.Contains($"--channel-{c}-text:", StringComparison.Ordinal)
                                                          || !css.Contains($".channel-pill-{c} ", StringComparison.Ordinal)), Is.Empty);
        }

        void LatestByChannel_WhenListHasMoreChannels_ShouldGiveOneVersionForEach()
        {
            var channels = AppChannels.Parse(StandardText + ";Avant-première:violet:10");

            Assert.That(channels.LatestByChannel(["1.2.0", "10.0.1"]).Select(c => (c.Channel.Name, c.Version)),
                Is.EqualTo(new[] { ("Stable", "1.2.0"), ("Avant-première", "10.0.1") }));
        }

        void Default_WhenRead_ShouldHaveNoChannel()
        {
            Assert.That(Standard.All, Is.EqualTo(new[] { _Stable, _Beta }));
            Assert.That(AppChannels.Default.All, Is.Empty, "la base n'a aucun canal");
        }

        void Parse_WhenEntriesAreUnreadableOrRepeated_ShouldSkipThem()
        {
            var channels = AppChannels.Parse(" Stable : gray : 1 ;x:gray;Autre:brown:5;Bis:blue:1;stable:teal:6;Bêta:orange:2");

            Assert.That(channels.All, Is.EqualTo(new[] { _Stable, _Beta }));
        }

        void LatestByChannel_WhenProposedGiven_ShouldPreferItForItsChannelOnly()
        {
            var latest = _Channels.LatestByChannel(["1.2.0", "2.2.0"], "1.1.9");

            Assert.That(latest, Is.EqualTo(new[] { new AppChannelVersion(_Stable, "1.1.9"), new AppChannelVersion(_Beta, "2.2.0") }));
        }

        void Count_WhenVersionsGiven_ShouldCountEachChannelZeroIncluded() =>
            Assert.That(AppChannels.Parse(ThreeText).Count(["1.2.0", "1.0.2", "2.2.0", "5.3.0", null]),
                Is.EqualTo(new[] { (_Stable, 2), (_Beta, 1), (new AppChannel("Alpha", "violet", 3), 0) }));

        void Version_WhenLaboKnowsANewerVersionOfTheChannel_ShouldProposeIt() =>
            Assert.That(_Channels.Version("2.2.0", null, ["2.2.0", "2.3.0"]).Latest, Is.EqualTo("2.3.0"));

        void CatalogError_WhenTwoNamesGiveTheSameKey_ShouldRefuse()
        {
            Assert.Multiple(() =>
            {
                Assert.That(AppChannels.CatalogError("Bêta:gray:1;Beta:orange:2"), Is.Not.Null, "accents ignorés par la clé de l'adresse");
                Assert.That(AppChannels.CatalogError("Pré-prod:gray:1;Pre prod:orange:2"), Is.Not.Null, "ponctuation ignorée par la clé de l'adresse");
                Assert.That(AppChannels.CatalogError("!!!:gray:1"), Is.Not.Null, "une clé vide ne désigne aucun canal");
                Assert.That(AppChannels.CatalogError("Sans canal:gray:1"), Is.Not.Null, "clé réservée au filtre « Sans canal »");
                Assert.That(AppChannels.CatalogError("Sans version:gray:1"), Is.Not.Null, "clé réservée au filtre « Sans version »");
                Assert.That(AppChannels.Parse("Bêta:gray:1;Beta:orange:2").All, Has.Count.EqualTo(1), "la lecture garde le premier");
            });
        }

        void Key_WhenChannelNamed_ShouldBeAnAddressFriendlySlug() =>
            Assert.That(new[] { _Stable, _Beta, new AppChannel("Avant-première", "violet", 4) }.Select(AppChannels.Key),
                Is.EqualTo(new[] { "stable", "beta", "avant-premiere" }));
    }

    private static ClientParameterChoice Choice(string value) => new() { Value = value, Label = value };
}
