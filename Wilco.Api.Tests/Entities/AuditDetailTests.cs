using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Wilco.Connecteur.Zone;
using Wilco.Connecteur.Zone.Passkeys;

namespace Wilco.Api.Tests.Entities;

/// <summary>Audit detail in neutral form (Messages key and values), read in each person's language.</summary>
[TestFixture]
public sealed class AuditDetailTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Render_WhenAValueIsAMoment_ShouldReadItInLocalTime", Render_WhenAValueIsAMoment_ShouldReadItInLocalTime),
            ("Render_WhenARunIsRefused_ShouldSayTheReasonInWords", Render_WhenARunIsRefused_ShouldSayTheReasonInWords),
            ("Render_WhenAnAdminRequestIsWritten_ShouldNotMixLanguagesNorSayUtc", Render_WhenAnAdminRequestIsWritten_ShouldNotMixLanguagesNorSayUtc),
            ("Render_WhenAValueIsItselfADetail_ShouldRenderItInTheSameLanguage", Render_WhenAValueIsItselfADetail_ShouldRenderItInTheSameLanguage),
            ("Details_WhenTheEntryHasParts_ShouldReadInTheLanguageOfThePerson", Details_WhenTheEntryHasParts_ShouldReadInTheLanguageOfThePerson),
            ("FromJson_WhenTheDetailWasKept_ShouldRenderTheSame", FromJson_WhenTheDetailWasKept_ShouldRenderTheSame),
            ("Render_WhenTheDetailIsAMessagesKey_ShouldGiveEachLanguage", Render_WhenTheDetailIsAMessagesKey_ShouldGiveEachLanguage),
            ("Render_WhenTheDetailMixesKeysAndVerbatimText_ShouldKeepTheVerbatimTextInEachLanguage", Render_WhenTheDetailMixesKeysAndVerbatimText_ShouldKeepTheVerbatimTextInEachLanguage),
            ("Render_WhenAListWasWrittenWithoutSpaceAfterTheColon_ShouldKeepTheSpaceAndTheNewLines", Render_WhenAListWasWrittenWithoutSpaceAfterTheColon_ShouldKeepTheSpaceAndTheNewLines),
            ("TokenMark_ShouldExistInEachLanguage", TokenMark_ShouldExistInEachLanguage),
            ("Render_WhenAValueIsANumber_ShouldWriteItWithoutALanguageSeparator", Render_WhenAValueIsANumber_ShouldWriteItWithoutALanguageSeparator),
            ("Display_WhenAKeyIsUnknown_ShouldKeepTheWrittenText", Display_WhenAKeyIsUnknown_ShouldKeepTheWrittenText),
            ("Details_WhenTheEntryIsOlder_ShouldStayAsWritten", Details_WhenTheEntryIsOlder_ShouldStayAsWritten),
            ("Display_WhenTheEntryHasNoParts_ShouldKeepTheWrittenText", Display_WhenTheEntryHasNoParts_ShouldKeepTheWrittenText),
            ("FromJson_WhenThereIsNothingReadable_ShouldGiveNothing (null)", () => FromJson_WhenThereIsNothingReadable_ShouldGiveNothing(null)),
            ("""FromJson_WhenThereIsNothingReadable_ShouldGiveNothing ("")""", () => FromJson_WhenThereIsNothingReadable_ShouldGiveNothing("")),
            ("""FromJson_WhenThereIsNothingReadable_ShouldGiveNothing ("pas du json")""", () => FromJson_WhenThereIsNothingReadable_ShouldGiveNothing("pas du json")),
            ("""FromJson_WhenThereIsNothingReadable_ShouldGiveNothing ("[]")""", () => FromJson_WhenThereIsNothingReadable_ShouldGiveNothing("[]")),
            ("""FromJson_WhenThereIsNothingReadable_ShouldGiveNothing ("[{}]")""", () => FromJson_WhenThereIsNothingReadable_ShouldGiveNothing("[{}]")));

        void Render_WhenAListWasWrittenWithoutSpaceAfterTheColon_ShouldKeepTheSpaceAndTheNewLines()
        {
            // List text "… :{0}": an older line keeps "a, b" without a space before it, a newer line carries its own line break.
            var old = AuditDetail.Of(nameof(Messages.AuditText_Labo_GuacamoleRemoved), "a, b");
            var written = AuditDetail.Of(nameof(Messages.AuditText_Labo_GuacamoleRemoved), "\na\nb");
            Assert.Multiple(() =>
            {
                Assert.That(old.Render(Languages.French), Does.EndWith(" : a, b"));
                Assert.That(old.Render(Languages.English), Does.EndWith(": a, b"));
                Assert.That(written.Render(Languages.French), Does.EndWith(" :\na\nb"));
            });
        }

        void Render_WhenAValueIsAMoment_ShouldReadItInLocalTime()
        {
            var local = new DateTime(2026, 7, 11, 23, 32, 0, DateTimeKind.Local);
            var detail = AuditDetail.Of(nameof(Messages.AuditText_Passkey_Removed), new DateTimeOffset(local).ToUniversalTime().ToString("O"));
            Assert.That(detail.Render(Languages.French), Does.EndWith(" : 11/07/2026 23:32"));
        }

        void Render_WhenARunIsRefused_ShouldSayTheReasonInWords()
        {
            var run = AuditDetail.Of(nameof(Messages.AuditText_Passkey_RunRefused), "12", CodesPasskey.PorteeRevoquee);
            var key = AuditDetail.Of(nameof(Messages.AuditText_Passkey_TokenRefused), "7", "POST /nodes", CodesVeto.NonArme);
            var unknown = AuditDetail.Of(nameof(Messages.AuditText_Passkey_RunRefused), "12", "code-futur");
            string[] codes = [CodesVeto.NonArme, CodesVeto.CommandeNonSignee, CodesVeto.PorteeInvalide, CodesPasskey.PorteeRefusee, CodesPasskey.PorteeDepassee,
                CodesPasskey.PorteeRevoquee, CodesPasskey.SignatureRefusee, CodesPasskey.PersonneInactive, CodesPasskey.AucunePasskey];
            Assert.Multiple(() =>
            {
                Assert.That(run.Render(Languages.French), Is.EqualTo("Passage de la programmation 12 refusé : la signature a été annulée"));
                Assert.That(run.Render(Languages.English), Is.EqualTo("Run of schedule 12 refused: the signature was withdrawn"));
                Assert.That(key.Render(Languages.French), Is.EqualTo("Écriture de la clé 7 refusée : POST /nodes (aucune signature ne couvre cette action)"));
                Assert.That(unknown.Render(Languages.French), Does.EndWith(": code-futur"));
                Assert.That(codes.Where(c => PasskeyRefusalTexts.Of(c) == c), Is.Empty);
            });
        }

        void Render_WhenAnAdminRequestIsWritten_ShouldNotMixLanguagesNorSayUtc()
        {
            // "Donner Admin infra à X ; admin donné à X; to be confirmed ... 21:11 UTC" mixed French and English.
            var detail = AuditDetail.Of(nameof(Messages.Rights_Gesture_RoleGrant), "Admin infra", "claude") + AuditDetail.Of(nameof(Messages.Words_Semicolon))
                         + AuditDetail.Of(nameof(Messages.AuditText_Rev_AdminGiven), "claude") + AuditDetail.Of(nameof(Messages.Words_Semicolon))
                         + AuditDetail.Of(nameof(Messages.AuditText_Rev_RequestLocal), "2026-10-24 23:11", 0);
            var english = detail.Render(Languages.English);
            var french = detail.Render(Languages.French);

            Assert.Multiple(() =>
            {
                Assert.That(english, Does.Contain("admin given to claude").And.Contain("before 2026-10-24 23:11; links sent: 0").And.Not.Contain("UTC").And.Not.Contain("donné"));
                Assert.That(french, Does.Contain("admin donné à claude").And.Contain("avant le 2026-10-24 23:11 ; liens envoyés : 0").And.Not.Contain("UTC").And.Not.Contain("given"));
            });
        }

        void Render_WhenAValueIsItselfADetail_ShouldRenderItInTheSameLanguage()
        {
            var reason = AuditDetail.Of(nameof(Messages.NodeShell_EndOfSession));
            var detail = AuditDetail.Of(nameof(Messages.NodeShell_Audit_Closed), "pve1", reason);

            var back = AuditDetail.FromJson(detail.ToJson())!;

            Assert.Multiple(() =>
            {
                Assert.That(back.Render(Languages.French), Does.Contain(reason.Render(Languages.French)));
                Assert.That(back.Render(Languages.English), Does.Contain(reason.Render(Languages.English)));
                Assert.That(back.Render(Languages.English), Is.Not.EqualTo(back.Render(Languages.French)));
            });
        }

        void Details_WhenTheEntryHasParts_ShouldReadInTheLanguageOfThePerson()
        {
            var entry = new AuditEntryDto
            {
                Details = "pg_num de rbd : 32 → 64", DetailParts = AuditDetail.Of(nameof(Messages.Ceph_Pg_Audit), "rbd", 32, 64).ToJson()
            };

            Assert.Multiple(() =>
            {
                Assert.That(LanguageScope.Render(Languages.French, () => entry.Details), Is.EqualTo("pg_num de rbd : 32 → 64"));
                Assert.That(LanguageScope.Render(Languages.English, () => entry.Details), Is.EqualTo("pg_num of rbd: 32 → 64"));
            });
        }

        void FromJson_WhenTheDetailWasKept_ShouldRenderTheSame()
        {
            var detail = AuditDetail.Of(nameof(Messages.Ceph_Pg_Audit), "rbd", 32, 64) + "; " + "raison \"x\"";

            var back = AuditDetail.FromJson(detail.ToJson());

            Assert.Multiple(() =>
            {
                Assert.That(back, Is.Not.Null);
                Assert.That(back!.Render(Languages.English), Is.EqualTo(detail.Render(Languages.English)));
            });
        }

        void Render_WhenTheDetailIsAMessagesKey_ShouldGiveEachLanguage()
        {
            var detail = AuditDetail.Of(nameof(Messages.Ceph_Pg_Audit), "rbd", 32, 64);

            Assert.Multiple(() =>
            {
                Assert.That(detail.Render(Languages.French), Is.EqualTo("pg_num de rbd : 32 → 64"));
                Assert.That(detail.Render(Languages.English), Is.EqualTo("pg_num of rbd: 32 → 64"));
            });
        }

        void Render_WhenTheDetailMixesKeysAndVerbatimText_ShouldKeepTheVerbatimTextInEachLanguage()
        {
            var detail = AuditDetail.Of(nameof(Messages.Ceph_Pg_Audit), "rbd", 32, 64) + "; " + "HTTP 500 : volume introuvable";

            Assert.Multiple(() =>
            {
                Assert.That(detail.Render(Languages.French), Is.EqualTo("pg_num de rbd : 32 → 64; HTTP 500 : volume introuvable"));
                Assert.That(detail.Render(Languages.English), Is.EqualTo("pg_num of rbd: 32 → 64; HTTP 500 : volume introuvable"));
            });
        }

        void TokenMark_ShouldExistInEachLanguage()
        {
            var mark = AuditDetail.Of(nameof(Messages.Audit_TokenMark), 7);

            Assert.Multiple(() =>
            {
                Assert.That(mark.Render(Languages.French), Is.EqualTo("clé API/MCP n° 7"));
                Assert.That(mark.Render(Languages.English), Is.EqualTo("API/MCP key no. 7"));
            });
        }

        void Render_WhenAValueIsANumber_ShouldWriteItWithoutALanguageSeparator()
        {
            var detail = AuditDetail.Of(nameof(Messages.Ceph_Pg_Audit), "rbd", 1234567, 2.5);

            Assert.That(detail.Render(Languages.French), Does.Contain("1234567").And.Contain("2.5"));
        }

        void Display_WhenAKeyIsUnknown_ShouldKeepTheWrittenText()
        {
            var json = AuditDetail.Of("Cle_Disparue_Dune_Version", "x").ToJson();

            Assert.That(AuditDetail.Display("texte écrit", json), Is.EqualTo("texte écrit"));
        }

        void Details_WhenTheEntryIsOlder_ShouldStayAsWritten()
        {
            var entry = new AuditEntryDto { Details = "login=sam; enabled=True" };

            Assert.That(LanguageScope.Render(Languages.English, () => entry.Details), Is.EqualTo("login=sam; enabled=True"));
        }

        void Display_WhenTheEntryHasNoParts_ShouldKeepTheWrittenText() =>
            Assert.That(AuditDetail.Display("30 min → 45 min", null), Is.EqualTo("30 min → 45 min"));

        void FromJson_WhenThereIsNothingReadable_ShouldGiveNothing(string? json) => Assert.That(AuditDetail.FromJson(json), Is.Null);
    }
}
