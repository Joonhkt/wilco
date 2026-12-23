using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class OperationCatalogTests
{
    [Test]
    public void FunctionLabel_WhenDatacenterSchedulerGesture_ShouldNotFallBackToNodeFamily8()
    {
        for (var g = 81; g <= 86; g++)
            Assert.That(OperationCatalog.FunctionLabel(new OperationCode(OperationObjects.Datacenter, g)), Is.EqualTo("programmation"), "81.." + g);
    }

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("ToastMessage_WhenNumberedOperation_ShouldReadLikeTheMockup", ToastMessage_WhenNumberedOperation_ShouldReadLikeTheMockup),
            ("FunctionLabel_WhenGuestPool_ShouldNeverSayOsd", () => Assert.That(OperationCatalog.FunctionLabel(OperationCodes.ForAudit(AuditActions.GuestPool, null)!.Value),
                Is.EqualTo("pool de la VM"), "« Sa vie » : pas « OSD »")),
            ("FunctionLabel_WhenKnownGesture_ShouldGiveTheCatalogLabel", FunctionLabel_WhenKnownGesture_ShouldGiveTheCatalogLabel),
            ("Ago_WhenRecentOrOlder_ShouldReadLikeTheMockup", Ago_WhenRecentOrOlder_ShouldReadLikeTheMockup),
            ("ObjectLabel_WhenKnownOrUnknown_ShouldGiveItsLabelOrNull", ObjectLabel_WhenKnownOrUnknown_ShouldGiveItsLabelOrNull),
            ("FamilyLabel_WhenAClientOperationIsShownWithoutItsOwnEntry_ShouldNameItsGesture", FamilyLabel_WhenAClientOperationIsShownWithoutItsOwnEntry_ShouldNameItsGesture),
            ("ShortUpid_WhenPveOrPbsUpid_ShouldKeepNodeTypeAndTarget", ShortUpid_WhenPveOrPbsUpid_ShouldKeepNodeTypeAndTarget),
            ("FunctionLabel_WhenConfigurationGesture_ShouldBeNull", FunctionLabel_WhenConfigurationGesture_ShouldBeNull),
            ("ToastMessage_WhenNoNumber_ShouldBeNull", ToastMessage_WhenNoNumber_ShouldBeNull));

        void ToastMessage_WhenNumberedOperation_ShouldReadLikeTheMockup()
        {
            (string label, string number, OperationCatalog.Moment moment, string expected)[] table =
            [
                ("Redémarrer — compta2", "11131.26A-42", OperationCatalog.Moment.Launched, "Redémarrage de compta2 lancé"),
                ("Migration — sql-paris", "11211.26A-41", OperationCatalog.Moment.Launched, "Migration de sql-paris lancée"),
                ("Démarrer — app1", "11111.26A-3", OperationCatalog.Moment.Launched, "Démarrage d'app1 lancé"),
                ("Ressources — compta2", "11511.26A-7", OperationCatalog.Moment.Done, "Configuration de compta2 faite"),
                ("Démarrer : 3 VM", "11971.26A-9", OperationCatalog.Moment.Ended, "Opération groupée terminée"),
                ("Éteindre — compta2", "11121.26A-4", OperationCatalog.Moment.Launched, "Éteindre compta2 : lancé"),
                ("Éteindre — compta2", "11121.26A-4", OperationCatalog.Moment.Done, "Éteindre compta2 : fait"),
                ("Éteindre — app1", "11121.26A-4", OperationCatalog.Moment.Ended, "Éteindre app1 : terminé"),
            ];
            var fautes = new List<string>();
            foreach (var (label, number, moment, expected) in table)
                try { ToastMessage_WhenNumberedOperation_ShouldReadLikeTheMockupCas(label, number, moment, expected); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({label}, {number}, {moment}, {expected}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void FunctionLabel_WhenKnownGesture_ShouldGiveTheCatalogLabel()
        {
            (int obj, int function, string expected)[] table =
            [
                (11, 13, "redémarrer"),
                (11, 97, "opération groupée"),
                (31, 97, "opération groupée"),
                (21, 97, "lancer un outil"),
                (53, 41, "créer un snapshot"),
                (21, 99, "arrêter une tâche"),
                (11, 86, "RAM reprise"),
                (23, 86, "certificat"),
                (11, 85, "CPU de plusieurs VM"),
            ];
            var fautes = new List<string>();
            foreach (var (obj, function, expected) in table)
                try { FunctionLabel_WhenKnownGesture_ShouldGiveTheCatalogLabelCas(obj, function, expected); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({obj}, {function}, {expected}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void Ago_WhenRecentOrOlder_ShouldReadLikeTheMockup()
        {
            var zone = TimeZoneInfo.Utc;
            var now = new DateTimeOffset(2026, 10, 17, 22, 43, 0, TimeSpan.Zero);

            Assert.Multiple(() =>
            {
                Assert.That(OperationCatalog.Ago(now.AddSeconds(-20), now, zone), Is.EqualTo("à l'instant"));
                Assert.That(OperationCatalog.Ago(now.AddMinutes(-2), now, zone), Is.EqualTo("il y a 2 min"));
                Assert.That(OperationCatalog.Ago(now.AddHours(-3), now, zone), Is.EqualTo("il y a 3 h"));
                Assert.That(OperationCatalog.Ago(new DateTimeOffset(2026, 10, 16, 22, 0, 0, TimeSpan.Zero), now, zone), Is.EqualTo("hier 22:00"));
                Assert.That(OperationCatalog.Ago(new DateTimeOffset(2026, 10, 9, 8, 0, 0, TimeSpan.Zero), now, zone), Is.EqualTo("09/10"));
            });
        }

        void ObjectLabel_WhenKnownOrUnknown_ShouldGiveItsLabelOrNull()
        {
            Assert.Multiple(() =>
            {
                Assert.That(OperationCatalog.ObjectLabel(OperationObjects.Vm), Is.EqualTo("VM"));
                Assert.That(OperationCatalog.ObjectLabel(OperationObjects.Host), Is.EqualTo("nœud"));
                Assert.That(OperationCatalog.ObjectLabel(OperationObjects.Probe), Is.EqualTo("sonde"));
                Assert.That(OperationCatalog.ObjectLabel(98), Is.Null);
            });
        }

        void FamilyLabel_WhenAClientOperationIsShownWithoutItsOwnEntry_ShouldNameItsGesture()
        {
            // 5151 (operation requested from a client) seen from a step: its name (docs/numeros.md), no longer "configuration".
            Assert.Multiple(() =>
            {
                Assert.That(OperationCatalog.FamilyLabel(new OperationCode(51, 51)), Is.EqualTo("opération demandée"));
                Assert.That(OperationCatalog.FamilyLabel(new OperationCode(OperationObjects.Vm, 51)), Is.EqualTo("configuration"), "VM : configuration");
                Assert.That(OperationCatalog.FamilyLabel(new OperationCode(OperationObjects.Vm, 13)), Is.Null, "les autres familles ont leur geste");
            });
        }

        void ShortUpid_WhenPveOrPbsUpid_ShouldKeepNodeTypeAndTarget()
        {
            Assert.Multiple(() =>
            {
                Assert.That(OperationCatalog.ShortUpid("UPID:pve2:0000A1B2:0012C3D4:6710F2A3:qmreboot:104:amartin@pve!wilco:"), Is.EqualTo("pve2…qmreboot:104"));
                Assert.That(OperationCatalog.ShortUpid("UPID:pbs1:00001234:00ABCDEF:00000002:6710F2A3:garbage_collection:store1:root@pam:"),
                    Is.EqualTo("pbs1…garbage_collection:store1"));
                Assert.That(OperationCatalog.ShortUpid("pas un UPID"), Is.EqualTo("pas un UPID"));
            });
        }

        void FunctionLabel_WhenConfigurationGesture_ShouldBeNull()
        {
            // Family 5: an action specific to each object, no common label (the journal keeps its own).
            Assert.That(OperationCatalog.FunctionLabel(new OperationCode(OperationObjects.Vm, 51)), Is.Null);
        }

        void ToastMessage_WhenNoNumber_ShouldBeNull()
        {
            Assert.That(OperationCatalog.ToastMessage("Redémarrer — compta2", null, OperationCatalog.Moment.Launched), Is.Null, "le message habituel reste");
        }
    }

    private static void FunctionLabel_WhenKnownGesture_ShouldGiveTheCatalogLabelCas(int obj, int function, string expected)
    {
        Assert.That(OperationCatalog.FunctionLabel(new OperationCode(obj, function)), Is.EqualTo(expected));
    }

    private static void ToastMessage_WhenNumberedOperation_ShouldReadLikeTheMockupCas(string label, string number, OperationCatalog.Moment moment, string expected)
    {
        Assert.That(OperationCatalog.ToastMessage(label, number, moment), Is.EqualTo(expected));
    }
}
