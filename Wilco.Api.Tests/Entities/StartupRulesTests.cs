using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Start order of a VM (Proxmox "startup"): reading, writing, field checks, node order, summary.</summary>
[TestFixture]
public sealed class StartupRulesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Validate_WhenTheApiReceivesOutOfRangeValues_ShouldRefuse", Validate_WhenTheApiReceivesOutOfRangeValues_ShouldRefuse),
            ("Summary_WhenShownOnTheCard_ShouldSayOrderAndPause", Summary_WhenShownOnTheCard_ShouldSayOrderAndPause),
            ("Format_WhenSomeValuesAreEmpty_ShouldWriteOnlyTheOthers", Format_WhenSomeValuesAreEmpty_ShouldWriteOnlyTheOthers),
            ("Sequence_WhenSomeVmsHaveNoOrder_ShouldPutThemAfterTheNumberedOnes", Sequence_WhenSomeVmsHaveNoOrder_ShouldPutThemAfterTheNumberedOnes),
            ("""Parse_WhenProxmoxWritesStartup_ShouldReadOrderUpAndDown ("order=2,up=30,down=60", 2, 30, 60)""", () => Parse_WhenProxmoxWritesStartup_ShouldReadOrderUpAndDown("order=2,up=30,down=60", 2, 30, 60)),
            ("""Parse_WhenProxmoxWritesStartup_ShouldReadOrderUpAndDown ("2", 2, null, null)""", () => Parse_WhenProxmoxWritesStartup_ShouldReadOrderUpAndDown("2", 2, null, null)),
            ("""Parse_WhenProxmoxWritesStartup_ShouldReadOrderUpAndDown ("up=30", null, 30, null)""", () => Parse_WhenProxmoxWritesStartup_ShouldReadOrderUpAndDown("up=30", null, 30, null)),
            ("""Parse_WhenProxmoxWritesStartup_ShouldReadOrderUpAndDown (" order = 3 , down=300 ", 3, null, 300)""", () => Parse_WhenProxmoxWritesStartup_ShouldReadOrderUpAndDown(" order = 3 , down=300 ", 3, null, 300)),
            ("""Parse_WhenProxmoxWritesStartup_ShouldReadOrderUpAndDown ("order=x,up=-5", null, null, null)""", () => Parse_WhenProxmoxWritesStartup_ShouldReadOrderUpAndDown("order=x,up=-5", null, null, null)),
            ("Parse_WhenProxmoxWritesStartup_ShouldReadOrderUpAndDown (null, null, null, null)", () => Parse_WhenProxmoxWritesStartup_ShouldReadOrderUpAndDown(null, null, null, null)),
            ("""OrderError_WhenTyped_ShouldAcceptOnlyEmptyOrAWholeNumber ("", true)""", () => OrderError_WhenTyped_ShouldAcceptOnlyEmptyOrAWholeNumber("", true)),
            ("""OrderError_WhenTyped_ShouldAcceptOnlyEmptyOrAWholeNumber ("0", true)""", () => OrderError_WhenTyped_ShouldAcceptOnlyEmptyOrAWholeNumber("0", true)),
            ("""OrderError_WhenTyped_ShouldAcceptOnlyEmptyOrAWholeNumber ("12", true)""", () => OrderError_WhenTyped_ShouldAcceptOnlyEmptyOrAWholeNumber("12", true)),
            ("""OrderError_WhenTyped_ShouldAcceptOnlyEmptyOrAWholeNumber ("2.5", false)""", () => OrderError_WhenTyped_ShouldAcceptOnlyEmptyOrAWholeNumber("2.5", false)),
            ("""OrderError_WhenTyped_ShouldAcceptOnlyEmptyOrAWholeNumber ("2,5", false)""", () => OrderError_WhenTyped_ShouldAcceptOnlyEmptyOrAWholeNumber("2,5", false)),
            ("""OrderError_WhenTyped_ShouldAcceptOnlyEmptyOrAWholeNumber ("-1", false)""", () => OrderError_WhenTyped_ShouldAcceptOnlyEmptyOrAWholeNumber("-1", false)),
            ("""DelayError_WhenTyped_ShouldAcceptFrom0To3600 ("", true)""", () => DelayError_WhenTyped_ShouldAcceptFrom0To3600("", true)),
            ("""DelayError_WhenTyped_ShouldAcceptFrom0To3600 ("3600", true)""", () => DelayError_WhenTyped_ShouldAcceptFrom0To3600("3600", true)),
            ("""DelayError_WhenTyped_ShouldAcceptFrom0To3600 ("4000", false)""", () => DelayError_WhenTyped_ShouldAcceptFrom0To3600("4000", false)),
            ("""DelayError_WhenTyped_ShouldAcceptFrom0To3600 ("abc", false)""", () => DelayError_WhenTyped_ShouldAcceptFrom0To3600("abc", false)));

        void Validate_WhenTheApiReceivesOutOfRangeValues_ShouldRefuse() =>
            Assert.Multiple(() =>
            {
                Assert.That(StartupRules.Validate(new GuestStartupRequest { Order = 2, Up = 30, Down = 300 }), Is.Null);
                Assert.That(StartupRules.Validate(new GuestStartupRequest()), Is.Null);
                Assert.That(StartupRules.Validate(new GuestStartupRequest { Order = -1 }), Is.Not.Null);
                Assert.That(StartupRules.Validate(new GuestStartupRequest { Up = 3601 }), Is.Not.Null);
                Assert.That(StartupRules.Validate(new GuestStartupRequest { Down = -5 }), Is.Not.Null);
            });

        void Summary_WhenShownOnTheCard_ShouldSayOrderAndPause() =>
            Assert.Multiple(() =>
            {
                Assert.That(StartupRules.Summary(true, new GuestStartup(2, 30, null)), Is.EqualTo("avec le nœud, ordre 2, pause 30 s"));
                Assert.That(StartupRules.Summary(true, new GuestStartup(2, null, null)), Is.EqualTo("avec le nœud, ordre 2"));
                Assert.That(StartupRules.Summary(true, GuestStartup.None), Is.EqualTo("avec le nœud, sans ordre défini"));
                Assert.That(StartupRules.Summary(false, new GuestStartup(2, 30, null)), Is.EqualTo("pas avec le nœud"));
                Assert.That(StartupRules.Detail(new GuestStartup(3, 30, null)), Is.EqualTo("ordre 3, pause 30 s, arrêt 180 s"));
            });

        void Format_WhenSomeValuesAreEmpty_ShouldWriteOnlyTheOthers() =>
            Assert.Multiple(() =>
            {
                Assert.That(StartupRules.Format(new GuestStartup(3, null, 300)), Is.EqualTo("order=3,down=300"));
                Assert.That(StartupRules.Format(GuestStartup.None), Is.Empty);
                Assert.That(StartupRules.Parse(StartupRules.Format(new GuestStartup(1, 20, 90))), Is.EqualTo(new GuestStartup(1, 20, 90)));
            });

        void Sequence_WhenSomeVmsHaveNoOrder_ShouldPutThemAfterTheNumberedOnes()
        {
            var list = StartupRules.Sequence([new(104, "ci-runner-02", null, null), new(101, "dev-web-01", 2, 30), new(100, "dns-01", 1, 20),
                new(102, "dev-docker-01", 3, null), new(103, "sandbox-qa", null, null)]);

            Assert.That(list.Select(i => i.VmId), Is.EqualTo(new[] { 100, 101, 102, 103, 104 }));
        }

        void Parse_WhenProxmoxWritesStartup_ShouldReadOrderUpAndDown(string? raw, int? order, int? up, int? down) =>
            Assert.That(StartupRules.Parse(raw), Is.EqualTo(new GuestStartup(order, up, down)));

        void OrderError_WhenTyped_ShouldAcceptOnlyEmptyOrAWholeNumber(string text, bool ok) =>
            Assert.That(StartupRules.OrderError(text) is null, Is.EqualTo(ok));

        void DelayError_WhenTyped_ShouldAcceptFrom0To3600(string text, bool ok) =>
            Assert.That(StartupRules.DelayError(text) is null, Is.EqualTo(ok));
    }
}
