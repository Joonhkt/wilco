using Entities.Models;
using Entities.Settings;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Plain words: agreement without "(s)", Ceph vocabulary, grouped notifications, team tools, reserved share.</summary>
[TestFixture]
public sealed class PlainWordsTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("PgState_WhenCephState_ShouldSayItInWords", PgState_WhenCephState_ShouldSayItInWords),
            ("Group_WhenSameNotificationOnSeveralChannels_ShouldHoldOneLine", Group_WhenSameNotificationOnSeveralChannels_ShouldHoldOneLine),
            ("PgLines_WhenStatesSayTheSame_ShouldShowOneLinePerLabel", PgLines_WhenStatesSayTheSame_ShouldShowOneLinePerLabel),
            ("Check_WhenKnownOrUnknownCode_ShouldTranslateOrKeepIt", Check_WhenKnownOrUnknownCode_ShouldTranslateOrKeepIt),
            ("TeamTools_WhenSetting_ShouldKeepNamedHttpLinks", TeamTools_WhenSetting_ShouldKeepNamedHttpLinks),
            ("TeamToolsError_WhenAnEntryIsUnreadable_ShouldNameItAndRefuseTheSetting", TeamToolsError_WhenAnEntryIsUnreadable_ShouldNameItAndRefuseTheSetting),
            ("""N_WhenCount_ShouldAgreeInFrench (0, "0 tâche")""", () => N_WhenCount_ShouldAgreeInFrench(0, "0 tâche")),
            ("""N_WhenCount_ShouldAgreeInFrench (1, "1 tâche")""", () => N_WhenCount_ShouldAgreeInFrench(1, "1 tâche")),
            ("""N_WhenCount_ShouldAgreeInFrench (3, "3 tâches")""", () => N_WhenCount_ShouldAgreeInFrench(3, "3 tâches")),
            ("Percent_WhenReservedShare_ShouldReadAsPercent", Percent_WhenReservedShare_ShouldReadAsPercent));

        void PgState_WhenCephState_ShouldSayItInWords()
        {
            (string state, string expected)[] table =
            [
                ("active+clean", "sains"),
                ("active+clean+scrubbing+deep", "en vérification complète"),
                ("active+undersized+degraded", "copie manquante"),
                ("active+remapped+backfilling", "en déplacement"),
                ("active+clean+remapped", "en déplacement"),
                ("active+remapped+backfill_wait", "en attente de déplacement"),
                ("active+recovering+degraded", "copie manquante"),
                ("active+recovering", "en reconstruction"),
                ("active+recovery_wait", "en attente de reconstruction"),
                ("peering", "en mise en route"),
                ("activating+remapped", "en mise en route"),
                ("down+peering", "inaccessibles"),
                ("undersized+degraded+peered", "inaccessibles"),
                ("active+clean+inconsistent", "abîmés, à réparer"),
            ];
            var fautes = new List<string>();
            foreach (var (state, expected) in table)
                try { PgState_WhenCephState_ShouldSayItInWordsCas(state, expected); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({state}, {expected}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void Group_WhenSameNotificationOnSeveralChannels_ShouldHoldOneLine()
        {
            var at = new DateTimeOffset(2026, 10, 14, 10, 0, 0, TimeSpan.Zero);
            NotificationDto N(long id, NotificationChannel channel, string subject, int seconds, NotificationStatus status = NotificationStatus.Sent) =>
                new() { Id = id, Channel = channel, Subject = subject, CreatedAt = at.AddSeconds(seconds), Status = status };

            var groups = NotificationGrouping.Group(
            [
                N(1, NotificationChannel.Email, "Santé", 0), N(2, NotificationChannel.Teams, "Santé", -2, NotificationStatus.Failed),
                N(3, NotificationChannel.Email, "Santé", -300), N(4, NotificationChannel.Email, "Autre", -301)
            ]);

            Assert.Multiple(() =>
            {
                Assert.That(groups.Select(g => g.Select(n => n.Id)), Is.EqualTo(new[] { new long[] { 1, 2 }, [3], [4] }));
                Assert.That(NotificationGrouping.Worst(groups[0]), Is.EqualTo(NotificationStatus.Failed));
            });
        }

        void PgLines_WhenStatesSayTheSame_ShouldShowOneLinePerLabel()
        {
            // Two rows "relocating" and one wrongly "unavailable" during a relocation.
            CephPgStateDto State(string state, int count) => new() { State = state, Count = count };

            var lines = CephWords.PgLines([State("active+clean", 218), State("active+remapped+backfill_wait", 12), State("active+remapped+backfilling", 2),
                State("active+clean+remapped", 1), State("activating+remapped", 1), State("active+clean+scrubbing", 3)]);

            Assert.That(lines.Select(l => (l.Label, l.Count)), Is.EqualTo(new[]
            {
                ("sains", 218), ("en attente de déplacement", 12), ("en déplacement", 3), ("en mise en route", 1), ("en vérification", 3)
            }));
            Assert.That(lines[2].States, Is.EqualTo("active+remapped+backfilling, active+clean+remapped"));
            Assert.That(lines[0].Clean && !lines[2].Clean, Is.True);
        }

        void Check_WhenKnownOrUnknownCode_ShouldTranslateOrKeepIt()
        {
            Assert.Multiple(() =>
            {
                Assert.That(CephWords.Check("POOL_TOO_FEW_PGS"), Is.EqualTo("Trop peu de placement groups dans un pool"));
                Assert.That(CephWords.Check("NOUVEAU_CODE"), Is.EqualTo("NOUVEAU_CODE"));
            });
        }

        void TeamTools_WhenSetting_ShouldKeepNamedHttpLinks() =>
            Assert.That(WebLinks.TeamTools("Semaphore=https://semaphore.example.com, Grafana=http://grafana.example.com:3000\nmauvais=ftp://x, sans-adresse"),
                Is.EqualTo(new[] { ("Semaphore", "https://semaphore.example.com"), ("Grafana", "http://grafana.example.com:3000") }));

        void TeamToolsError_WhenAnEntryIsUnreadable_ShouldNameItAndRefuseTheSetting() =>
            Assert.Multiple(() =>
            {
                Assert.That(WebLinks.TeamToolsError("Semaphore=https://semaphore.example.com, sans-egal-ni-url"), Is.EqualTo("sans-egal-ni-url"));
                Assert.That(WebLinks.TeamToolsError("Grafana=ftp://x"), Is.EqualTo("Grafana=ftp://x"));
                Assert.That(WebLinks.TeamToolsError("Grafana=http://g.lan:3000\nSemaphore=https://s.lan"), Is.Null);
                Assert.That(WebLinks.TeamToolsError(""), Is.Null);
                Assert.That(SettingRules.Validate(InterfaceSettings.TeamLinks, "sans-egal-ni-url"), Is.Not.Null);
                Assert.That(SettingRules.Validate(InterfaceSettings.TeamLinks, "Grafana=https://grafana.example.com"), Is.Null);
            });

        void N_WhenCount_ShouldAgreeInFrench(long count, string expected) =>
            Assert.That(Words.N(count, "tâche", "tâches"), Is.EqualTo(expected));

        void Percent_WhenReservedShare_ShouldReadAsPercent() =>
            Assert.That(CapacitySimulation.Percent(0.55), Is.EqualTo("55 %"));
    }

    private static void PgState_WhenCephState_ShouldSayItInWordsCas(string state, string expected) =>
        Assert.That(CephWords.PgState(state), Is.EqualTo(expected));
}
