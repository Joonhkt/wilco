using Entities.Localization;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Accents removed and identifiers (slugs): slugs are stored (theme, channel, proposed account, readable address), their output must
///     not move when they go through the common core.
/// </summary>
[TestFixture]
public sealed class TextFoldTests
{
    private const string Long = "abcdefghi abcdefghi abcdefghi abcdefghi abcdefghi";

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("AppIdentitySlug_ShouldKeepItsOutput", AppIdentitySlug_ShouldKeepItsOutput),
            ("ChannelKeyAndReadableSlug_ShouldKeepTheirOutput", ChannelKeyAndReadableSlug_ShouldKeepTheirOutput),
            ("""ThemeTokensSlug_ShouldKeepItsOutput ("Ops Été / Hiver", "ops-ete-hiver")""", () => ThemeTokensSlug_ShouldKeepItsOutput("Ops Été / Hiver", "ops-ete-hiver")),
            ("""ThemeTokensSlug_ShouldKeepItsOutput ("Ærø Straße 3", "r-stra-e-3")""", () => ThemeTokensSlug_ShouldKeepItsOutput("Ærø Straße 3", "r-stra-e-3")),
            ("""ThemeTokensSlug_ShouldKeepItsOutput ("", "")""", () => ThemeTokensSlug_ShouldKeepItsOutput("", "")),
            ("""ThemeTokensSlug_ShouldKeepItsOutput ("123 go", "123-go")""", () => ThemeTokensSlug_ShouldKeepItsOutput("123 go", "123-go")),
            ("""ThemeTokensSlug_ShouldKeepItsOutput (Long, "abcdefghi-abcdefghi-abcdefghi-abcdefghi")""", () => ThemeTokensSlug_ShouldKeepItsOutput(Long, "abcdefghi-abcdefghi-abcdefghi-abcdefghi")),
            ("""Fold_ShouldLowerAndDropAccents ("Équipe NORD", "equipe nord")""", () => Fold_ShouldLowerAndDropAccents("Équipe NORD", "equipe nord")),
            ("""Fold_ShouldLowerAndDropAccents ("Ærø", "ærø")""", () => Fold_ShouldLowerAndDropAccents("Ærø", "ærø")),
            ("""Fold_ShouldLowerAndDropAccents ("", "")""", () => Fold_ShouldLowerAndDropAccents("", "")),
            ("""Strip_ShouldOnlyDropAccents ("Win Sérver", "Win Server")""", () => Strip_ShouldOnlyDropAccents("Win Sérver", "Win Server")),
            ("""Strip_ShouldOnlyDropAccents ("Ærø", "Ærø")""", () => Strip_ShouldOnlyDropAccents("Ærø", "Ærø")));

        void AppIdentitySlug_ShouldKeepItsOutput()
        {
            (string name, string expected)[] table =
            [
                ("  Équipe -- Nord  ", "equipe-nord"),
                ("Ærø Straße 3", "r-stra-e-3"),
                ("Kelvin K", "kelvin-k"),
                ("--x--", "x"),
                ("", "app"),
                ("Ünïcödé_Name.v2", "unicode-name-v2"),
                ("123 go", "app-123-go"),
            ];
            var fautes = new List<string>();
            foreach (var (name, expected) in table)
                try { AppIdentitySlug_ShouldKeepItsOutputCas(name, expected); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({name}, {expected}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void ChannelKeyAndReadableSlug_ShouldKeepTheirOutput()
        {
            (string name, string expected)[] table =
            [
                ("Avant-Première", "avant-premiere"),
                ("  Équipe -- Nord  ", "equipe-nord"),
                ("Ærø Straße 3", "r-stra-e-3"),
                ("Kelvin K", "kelvin-k"),
                ("123 go", "123-go"),
                (Long, "abcdefghi-abcdefghi-abcdefghi-abcdefghi-abcdefghi"),
            ];
            var fautes = new List<string>();
            foreach (var (name, expected) in table)
                try { ChannelKeyAndReadableSlug_ShouldKeepTheirOutputCas(name, expected); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({name}, {expected}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void ThemeTokensSlug_ShouldKeepItsOutput(string name, string expected) => Assert.That(ThemeTokens.Slug(name), Is.EqualTo(expected));

        void Fold_ShouldLowerAndDropAccents(string text, string expected) => Assert.That(TextFold.Fold(text), Is.EqualTo(expected));

        void Strip_ShouldOnlyDropAccents(string text, string expected) => Assert.That(TextFold.Strip(text), Is.EqualTo(expected));
    }

    private static void AppIdentitySlug_ShouldKeepItsOutputCas(string name, string expected) => Assert.That(AppIdentity.Slug(name), Is.EqualTo(expected));

    private static void ChannelKeyAndReadableSlug_ShouldKeepTheirOutputCas(string name, string expected) =>
        Assert.Multiple(() =>
        {
            Assert.That(AppChannels.Key(new AppChannel(name, "#000000", 1)), Is.EqualTo(expected));
            Assert.That(ReadableUrlRules.Slug(name), Is.EqualTo(expected));
        });
}
