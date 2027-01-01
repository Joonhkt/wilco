using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>New VM in series: suggested list, errors on the row, greyed button, re-check by the API.</summary>
[TestFixture]
public sealed class NewVmSeriesRulesTests
{
    private static readonly string[] _Used = ["web-02", "dev-web-01"];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Created_WhenOneVmFailed_ShouldKeepOnlyTheCreatedOnes", Created_WhenOneVmFailed_ShouldKeepOnlyTheCreatedOnes),
            ("Refusal_WhenTheApiRechecks_ShouldRefuseCountRepeatsAndBadNames", Refusal_WhenTheApiRechecks_ShouldRefuseCountRepeatsAndBadNames),
            ("NameRefusal_WhenTakenRepeatedOrEmpty_ShouldSayWhyOnTheRow", NameRefusal_WhenTakenRepeatedOrEmpty_ShouldSayWhyOnTheRow),
            ("Propose_WhenTheFirstNameHasNoCounter_ShouldNumberItLikeTheOthers", Propose_WhenTheFirstNameHasNoCounter_ShouldNumberItLikeTheOthers),
            ("Resize_WhenGrowing_ShouldKeepEditedRowsAndFollowTheLastOne", Resize_WhenGrowing_ShouldKeepEditedRowsAndFollowTheLastOne),
            ("Rename_WhenTheFirstNameIsTypedAgain_ShouldMoveOnlyTheProposedRows", Rename_WhenTheFirstNameIsTypedAgain_ShouldMoveOnlyTheProposedRows),
            ("OctetSuggestions_WhenAnIpIsTaken_ShouldProposeTheFirstAfterTheSeriesNotRefused", OctetSuggestions_WhenAnIpIsTaken_ShouldProposeTheFirstAfterTheSeriesNotRefused),
            ("OctetRepeated_WhenTwoRowsHaveTheSameIp_ShouldFlagTheSecond", OctetRepeated_WhenTwoRowsHaveTheSameIp_ShouldFlagTheSecond),
            ("Blocker_WhenRowsAreWrong_ShouldCountThemAndNameEach", Blocker_WhenRowsAreWrong_ShouldCountThemAndNameEach),
            ("Edited_WhenARowDiffersFromTheProposal_ShouldSayModified", Edited_WhenARowDiffersFromTheProposal_ShouldSayModified),
            ("NameSuggestion_WhenTaken_ShouldProposeAFreeNameOutsideTheList", NameSuggestion_WhenTaken_ShouldProposeAFreeNameOutsideTheList),
            ("OctetSuggestions_WhenEveryRowIsEmpty_ShouldGiveEachRowItsOwnFreeOneFromTheVnetSuggestion", OctetSuggestions_WhenEveryRowIsEmpty_ShouldGiveEachRowItsOwnFreeOneFromTheVnetSuggestion),
            ("Propose_WhenThreeVms_ShouldTakeTheNextFreeNamesAndFollowingIps", Propose_WhenThreeVms_ShouldTakeTheNextFreeNamesAndFollowingIps),
            ("Propose_WhenNoIpTyped_ShouldLeaveTheIpsEmpty", Propose_WhenNoIpTyped_ShouldLeaveTheIpsEmpty),
            ("OctetSuggestions_WhenTheVnetSuggestionIsRefused_ShouldSkipIt", OctetSuggestions_WhenTheVnetSuggestionIsRefused_ShouldSkipIt),
            ("Title_WhenThreeVms_ShouldNameTheFirstAndTheLast", Title_WhenThreeVms_ShouldNameTheFirstAndTheLast));

        void Created_WhenOneVmFailed_ShouldKeepOnlyTheCreatedOnes()
        {
            var job = new JobDto
            {
                Id = "j", Tool = ToolIds.NewVm, Title = "t", DatacenterId = "dc", DatacenterName = "Lyon", RequestedBy = "dev", State = JobState.Warning,
                Origin = NewVmSeriesRules.Origin("dc", [120041, 120042, 120043]),
                Phases = [Phase(0), Phase(1), Phase(2)],
                Steps = [Step(0, JobState.Ok), Step(1, JobState.Ok), Step(2, JobState.Error)]
            };

            Assert.Multiple(() =>
            {
                Assert.That(job.Origin, Is.EqualTo("/datacenters/dc/vms/120041?serie=120041,120042,120043"));
                Assert.That(NewVmSeriesRules.Origin("dc", [120041]), Is.EqualTo("/datacenters/dc/vms/120041"), "une seule VM : la fiche, comme avant");
                Assert.That(NewVmSeriesRules.Created(job), Is.EqualTo(("dc", (IReadOnlyList<int>)[120041, 120042])).Using<(string, IReadOnlyList<int>)?>(
                    (a, b) => a!.Value.Item1 == b!.Value.Item1 && a.Value.Item2.SequenceEqual(b.Value.Item2)));
                Assert.That(NewVmSeriesRules.Created(job with { State = JobState.Running }), Is.Null, "pas finie");
                Assert.That(NewVmSeriesRules.Created(job with { Origin = "/datacenters/dc/vms/120041" }), Is.Null, "une seule VM : l'offre d'avant");
            });

            static JobPhaseDto Phase(int i) => new() { Index = i, Label = $"Créer web-0{i + 1}", Planned = true, Blocking = false };
            static JobStepDto Step(int phase, JobState state) => new() { Index = phase, Phase = phase, Label = "Créer", State = state };
        }

        void Refusal_WhenTheApiRechecks_ShouldRefuseCountRepeatsAndBadNames()
        {
            var ok = new[] { new NewVmSeriesItem("web-01", 41), new("web-02", 42) };

            Assert.Multiple(() =>
            {
                Assert.That(NewVmSeriesRules.Refusal(ok, 10), Is.Null);
                Assert.That(NewVmSeriesRules.Refusal([ok[0]], 10), Is.EqualTo("De 2 à 10 VM d'un coup."), "une seule : pas une série");
                Assert.That(NewVmSeriesRules.Refusal(ok, 1), Is.EqualTo("De 2 à 2 VM d'un coup."), "au-delà du plafond");
                Assert.That(NewVmSeriesRules.Refusal([ok[0], new("Web-01", 42)], 10), Is.EqualTo("« web-01 » est deux fois dans la liste."));
                Assert.That(NewVmSeriesRules.Refusal([ok[0], new("web-02", 41)], 10), Is.EqualTo("Le dernier nombre 41 est deux fois dans la liste."));
                Assert.That(NewVmSeriesRules.Refusal([new("web-01", 0), new("web-02", 0)], 10, onBridge: true), Is.Null, "sur un pont : pas de dernier nombre");
                Assert.That(NewVmSeriesRules.Refusal([ok[0], new("web 02", 42)], 10), Is.Not.Null, "nom hors règle Proxmox");
            });
        }

        void NameRefusal_WhenTakenRepeatedOrEmpty_ShouldSayWhyOnTheRow()
        {
            var items = new[] { new NewVmSeriesItem("web-01", 41), new("dev-web-01", 42), new("WEB-01", 43), new(" ", 44), new("web-05", 45) };

            Assert.Multiple(() =>
            {
                Assert.That(NewVmSeriesRules.NameRefusal(items, 0, _Used), Is.Null);
                Assert.That(NewVmSeriesRules.NameRefusal(items, 1, _Used), Is.EqualTo("« dev-web-01 » existe déjà"));
                Assert.That(NewVmSeriesRules.NameRefusal(items, 2, _Used), Is.EqualTo("nom déjà dans la liste"), "casse ignorée");
                Assert.That(NewVmSeriesRules.NameRefusal(items, 3, _Used), Is.EqualTo("nom à saisir"));
                Assert.That(NewVmSeriesRules.NameRefusal(items, 4, _Used), Is.Null);
            });
        }

        void Propose_WhenTheFirstNameHasNoCounter_ShouldNumberItLikeTheOthers()
        {
            // The list suggested "web, web-02, web-03": the first VM without a number, the following ones with.
            var items = NewVmSeriesRules.Propose("web", null, 3, []);

            Assert.Multiple(() =>
            {
                Assert.That(items.Select(i => i.Name), Is.EqualTo(new[] { "web-01", "web-02", "web-03" }));
                Assert.That(NewVmSeriesRules.Title(items), Is.EqualTo("Créer 3 VM : web-01 à web-03"));
                Assert.That(NewVmSeriesRules.Propose("web-1", null, 3, []).Select(i => i.Name), Is.EqualTo(new[] { "web-1", "web-2", "web-3" }), "un compteur saisi est gardé tel quel");
                Assert.That(NewVmSeriesRules.Propose("web", null, 1, []).Single().Name, Is.EqualTo("web"), "une seule VM : le nom saisi");
            });
        }

        void Rename_WhenTheFirstNameIsTypedAgain_ShouldMoveOnlyTheProposedRows()
        {
            IReadOnlyList<NewVmSeriesItem> rows = [new("web-02", 51), new("web-03", 52), new("db", 53), new("web-05", 54)];
            // Emptied, then typed letter by letter.
            foreach (var typed in new[] { "", "a", "ap", "app" })
                rows = NewVmSeriesRules.Rename(rows, typed, ["app-03"]);

            Assert.That(rows.Select(r => (r.Name, r.Octet)), Is.EqualTo(new[] { ("app", 51), ("app-02", 52), ("db", 53), ("app-05", 54) }));
        }

        void Resize_WhenGrowing_ShouldKeepEditedRowsAndFollowTheLastOne()
        {
            var edited = new[] { new NewVmSeriesItem("web-01", 41), new("web-db", 50) };

            var items = NewVmSeriesRules.Resize(edited, 3, []);

            Assert.Multiple(() =>
            {
                Assert.That(items.Take(2), Is.EqualTo(edited), "lignes modifiées gardées");
                Assert.That(items[2], Is.EqualTo(new NewVmSeriesItem("web-db-02", 51)));
                Assert.That(NewVmSeriesRules.Resize(edited, 1, []), Is.EqualTo(new[] { edited[0] }), "retirées par la fin");
            });
        }

        void OctetSuggestions_WhenAnIpIsTaken_ShouldProposeTheFirstAfterTheSeriesNotRefused()
        {
            var items = new[] { new NewVmSeriesItem("web-01", 41), new("web-02", 12), new("web-03", 43) };

            Assert.Multiple(() =>
            {
                Assert.That(NewVmSeriesRules.OctetSuggestions(items, [1], VmIpRange.Default, [12], null)[1], Is.EqualTo(44));
                Assert.That(NewVmSeriesRules.OctetSuggestions(items, [1], VmIpRange.Default, [12, 44], null)[1], Is.EqualTo(45));
                Assert.That(NewVmSeriesRules.OctetSuggestions(items, [1], new VmIpRange(2, 43), [12], null), Is.Empty, "plage finie");
            });
        }

        void OctetRepeated_WhenTwoRowsHaveTheSameIp_ShouldFlagTheSecond()
        {
            var items = new[] { new NewVmSeriesItem("web-01", 41), new("web-02", 41), new("web-03", 0), new("web-04", 0) };

            Assert.Multiple(() =>
            {
                Assert.That(NewVmSeriesRules.OctetRepeated(items, 0), Is.Null);
                Assert.That(NewVmSeriesRules.OctetRepeated(items, 1), Is.EqualTo("IP déjà dans la liste"));
                Assert.That(NewVmSeriesRules.OctetRepeated(items, 3), Is.Null, "IP vide : à saisir, pas répétée");
            });
        }

        void Blocker_WhenRowsAreWrong_ShouldCountThemAndNameEach()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NewVmSeriesRules.Blocker([]), Is.Null);
                Assert.That(NewVmSeriesRules.Blocker([new NewVmSeriesProblem(1, "web-02", false, true), new NewVmSeriesProblem(2, "dev-web-01", true, false)]),
                    Is.EqualTo("2 VM à corriger :\nIP de web-02\nnom de la VM 3"));
                Assert.That(NewVmSeriesRules.Blocker([new NewVmSeriesProblem(0, "x", true, true)]), Is.EqualTo("1 VM à corriger : nom et IP de la VM 1"));
            });
        }

        void Edited_WhenARowDiffersFromTheProposal_ShouldSayModified()
        {
            var proposed = NewVmSeriesRules.Propose("web-01", 41, 2, []);
            var items = new[] { proposed[0], proposed[1] with { Octet = 50 } };

            Assert.Multiple(() =>
            {
                Assert.That(NewVmSeriesRules.Edited(items, proposed, 0), Is.False);
                Assert.That(NewVmSeriesRules.Edited(items, proposed, 1), Is.True);
            });
        }

        void NameSuggestion_WhenTaken_ShouldProposeAFreeNameOutsideTheList()
        {
            var items = new[] { new NewVmSeriesItem("web-01", 41), new("web-02", 42), new("dev-web-01", 43) };

            Assert.Multiple(() =>
            {
                Assert.That(NewVmSeriesRules.NameSuggestion(items, 2, _Used), Is.EqualTo("dev-web-02"));
                Assert.That(NewVmSeriesRules.NameSuggestion([new NewVmSeriesItem("web-01", 41), new("", 42)], 1, []), Is.EqualTo("web-02"),
                    "nom vide : la suite de la ligne d'avant");
            });
        }

        void OctetSuggestions_WhenEveryRowIsEmpty_ShouldGiveEachRowItsOwnFreeOneFromTheVnetSuggestion()
        {
            // The same IP, already taken, was suggested on each row.
            var items = new[] { new NewVmSeriesItem("web", 0), new("web-02", 0), new("web-03", 0) };

            var suggestions = NewVmSeriesRules.OctetSuggestions(items, [0, 1, 2], new VmIpRange(50, 149), [], 52);

            Assert.That(suggestions, Is.EqualTo(new Dictionary<int, int> { [0] = 52, [1] = 53, [2] = 54 }));
        }

        void Propose_WhenThreeVms_ShouldTakeTheNextFreeNamesAndFollowingIps()
        {
            var items = NewVmSeriesRules.Propose("web-01", 41, 3, _Used);

            Assert.That(items, Is.EqualTo(new[] { new NewVmSeriesItem("web-01", 41), new("web-03", 42), new("web-04", 43) }), "web-02 est pris : sauté");
        }

        void Propose_WhenNoIpTyped_ShouldLeaveTheIpsEmpty()
        {
            var items = NewVmSeriesRules.Propose("web", null, 2, []);

            Assert.That(items, Is.EqualTo(new[] { new NewVmSeriesItem("web-01", 0), new("web-02", 0) }));
        }

        void OctetSuggestions_WhenTheVnetSuggestionIsRefused_ShouldSkipIt()
        {
            var items = new[] { new NewVmSeriesItem("web", 0), new("web-02", 0) };

            Assert.That(NewVmSeriesRules.OctetSuggestions(items, [0, 1], new VmIpRange(50, 149), [52], 52).Values, Is.EqualTo(new[] { 53, 54 }));
        }

        void Title_WhenThreeVms_ShouldNameTheFirstAndTheLast()
        {
            Assert.That(NewVmSeriesRules.Title(NewVmSeriesRules.Propose("web-01", 41, 3, [])), Is.EqualTo("Créer 3 VM : web-01 à web-03"));
        }
    }
}
