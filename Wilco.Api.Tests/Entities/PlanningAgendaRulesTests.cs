using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Agenda shared by the schedulers: period, month grid, placement on the rows of the week, items of a day.</summary>
[TestFixture]
[SetCulture("fr-FR")]
public sealed class PlanningAgendaRulesTests
{
    // Lundi 26/10/2026.
    private static readonly DateOnly _Monday = new(2026, 10, 26);

    private static PlanningAgendaItem Item(string key, DateTime start, int minutes = 30, string title = "t") => new(key, start, minutes, title);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("MonthGrid_WhenNovember_ShouldRunMondayToSundayAndMarkTodayAndOtherMonths", MonthGrid_WhenNovember_ShouldRunMondayToSundayAndMarkTodayAndOtherMonths),
            ("DayItems_WhenBackgroundItems_ShouldKeepThemApartAndHideThemOnRequest", DayItems_WhenBackgroundItems_ShouldKeepThemApartAndHideThemOnRequest),
            ("DayItems_WhenMoreThanThree_ShouldKeepTheFirstThreeAndCountTheRest", DayItems_WhenMoreThanThree_ShouldKeepTheFirstThreeAndCountTheRest),
            ("RangeOf_WhenMonth_ShouldCoverEveryWeekThatTouchesIt (2026, 11, 6)", () => RangeOf_WhenMonth_ShouldCoverEveryWeekThatTouchesIt(2026, 11, 6)),
            ("RangeOf_WhenMonth_ShouldCoverEveryWeekThatTouchesIt (2026, 10, 5)", () => RangeOf_WhenMonth_ShouldCoverEveryWeekThatTouchesIt(2026, 10, 5)),
            ("RangeOf_WhenMonth_ShouldCoverEveryWeekThatTouchesIt (2026, 8, 6)", () => RangeOf_WhenMonth_ShouldCoverEveryWeekThatTouchesIt(2026, 8, 6)),
            ("RangeOf_WhenMonth_ShouldCoverEveryWeekThatTouchesIt (2027, 2, 4)", () => RangeOf_WhenMonth_ShouldCoverEveryWeekThatTouchesIt(2027, 2, 4)),
            ("Place_WhenTwoPassagesOverlap_ShouldPutThemOnTwoLanes", Place_WhenTwoPassagesOverlap_ShouldPutThemOnTwoLanes),
            ("Step_WhenMonthOrWeek_ShouldMoveByAMonthOrAWeek", Step_WhenMonthOrWeek_ShouldMoveByAMonthOrAWeek),
            ("Monday_WhenTheDayIsASunday_ShouldGiveTheMondayBefore", Monday_WhenTheDayIsASunday_ShouldGiveTheMondayBefore),
            ("SlotStart_WhenTheMinuteIsInsideASlot_ShouldRoundDownToTheSlot", SlotStart_WhenTheMinuteIsInsideASlot_ShouldRoundDownToTheSlot),
            ("ParseSlot_WhenTheAddressIsValid_ShouldGiveTheDayAndTheTime", ParseSlot_WhenTheAddressIsValid_ShouldGiveTheDayAndTheTime),
            ("ActionPlannerNew_WhenAnAgendaSlotIsGiven_ShouldAddTheDayAndTheTime", ActionPlannerNew_WhenAnAgendaSlotIsGiven_ShouldAddTheDayAndTheTime),
            ("ClickStep_WhenTheGridIsFinerThanHalfAnHour_ShouldBeHalfAnHour", ClickStep_WhenTheGridIsFinerThanHalfAnHour_ShouldBeHalfAnHour),
            ("ParseSlot_WhenTheDayIsMissingOrInvalid_ShouldGiveNothing", ParseSlot_WhenTheDayIsMissingOrInvalid_ShouldGiveNothing),
            ("BackupSchedule_WhenGivenADayAndATime_ShouldUseTheVzdumpFormat", BackupSchedule_WhenGivenADayAndATime_ShouldUseTheVzdumpFormat),
            ("Place_WhenOutsideTheWeek_ShouldDropThePassage", Place_WhenOutsideTheWeek_ShouldDropThePassage),
            ("Place_WhenShortPassagesGetAMinimalWidth_ShouldNotStackThemOnOneLane", Place_WhenShortPassagesGetAMinimalWidth_ShouldNotStackThemOnOneLane),
            ("AutoWindow_WhenPlaced_ShouldCoverFirstStartToLastEnd", AutoWindow_WhenPlaced_ShouldCoverFirstStartToLastEnd),
            ("RangeOf_WhenWeek_ShouldRunFromMondayToSunday", RangeOf_WhenWeek_ShouldRunFromMondayToSunday),
            ("Place_WhenAfterMidnightWithRowsStartingAtNoon_ShouldBelongToTheNightBefore", Place_WhenAfterMidnightWithRowsStartingAtNoon_ShouldBelongToTheNightBefore));

        void MonthGrid_WhenNovember_ShouldRunMondayToSundayAndMarkTodayAndOtherMonths()
        {
            var grid = PlanningAgendaRules.MonthGrid(new DateOnly(2026, 11, 10), new DateOnly(2026, 11, 3));

            Assert.Multiple(() =>
            {
                Assert.That(grid, Has.Count.EqualTo(6));
                Assert.That(grid.All(w => w.Count == 7), Is.True);
                Assert.That(grid[0][0].Date, Is.EqualTo(_Monday));
                Assert.That(grid[0][0].InMonth, Is.False, "26/10 est d'octobre");
                Assert.That(grid[0][6].Date, Is.EqualTo(new DateOnly(2026, 11, 1)));
                Assert.That(grid[0][6].InMonth, Is.True);
                Assert.That(grid.SelectMany(w => w).Where(d => d.IsToday).Select(d => d.Date), Is.EqualTo(new[] { new DateOnly(2026, 11, 3) }));
                Assert.That(grid[^1][6].Date, Is.EqualTo(new DateOnly(2026, 12, 6)));
            });
        }

        void DayItems_WhenBackgroundItems_ShouldKeepThemApartAndHideThemOnRequest()
        {
            var day = new DateOnly(2026, 11, 8);
            var items = new[] { Item("a", new DateTime(2026, 11, 8, 3, 0, 0)), Item("bk", new DateTime(2026, 11, 8, 22, 30, 0)) with { Background = true } };

            var shown = PlanningAgendaRules.DayItems(items, day);
            var hidden = PlanningAgendaRules.DayItems(items, day, showBackground: false);

            Assert.Multiple(() =>
            {
                Assert.That(shown.Shown.Select(i => i.Key), Is.EqualTo(new[] { "a" }));
                Assert.That(shown.Background.Select(i => i.Key), Is.EqualTo(new[] { "bk" }));
                Assert.That(shown.More, Is.Zero);
                Assert.That(hidden.Background, Is.Empty);
            });
        }

        void DayItems_WhenMoreThanThree_ShouldKeepTheFirstThreeAndCountTheRest()
        {
            var day = new DateOnly(2026, 11, 8);
            var items = Enumerable.Range(0, 5).Select(i => Item($"k{i}", new DateTime(2026, 11, 8, 6 - i, 0, 0))).ToList();
            items.Add(Item("other", new DateTime(2026, 11, 9, 1, 0, 0)));

            var shown = PlanningAgendaRules.DayItems(items, day);

            Assert.Multiple(() =>
            {
                Assert.That(shown.Shown.Select(i => i.Key), Is.EqualTo(new[] { "k4", "k3", "k2" }), "par ordre d'heure");
                Assert.That(shown.More, Is.EqualTo(2));
                Assert.That(shown.Background, Is.Empty);
            });
        }

        // November 2026: Monday 26/10 → Sunday 06/12; October 2026: 5 weeks; August 2026: 6 weeks; February 2027: 4 weeks.
        void RangeOf_WhenMonth_ShouldCoverEveryWeekThatTouchesIt(int year, int month, int weeks)
        {
            var range = PlanningAgendaRules.RangeOf(PlanningView.Month, new DateOnly(year, month, 15));

            Assert.Multiple(() =>
            {
                Assert.That(range.From.DayOfWeek, Is.EqualTo(DayOfWeek.Monday));
                Assert.That(range.To.DayOfWeek, Is.EqualTo(DayOfWeek.Sunday));
                Assert.That((range.To.DayNumber - range.From.DayNumber + 1) / 7, Is.EqualTo(weeks));
                Assert.That(range.From, Is.LessThanOrEqualTo(new DateOnly(year, month, 1)));
                Assert.That(range.To, Is.GreaterThanOrEqualTo(new DateOnly(year, month, 1).AddMonths(1).AddDays(-1)));
            });
        }

        void Place_WhenTwoPassagesOverlap_ShouldPutThemOnTwoLanes()
        {
            var placed = PlanningAgendaRules.Place(
                [Item("a", new DateTime(2026, 10, 26, 22, 0, 0), 60), Item("b", new DateTime(2026, 10, 26, 22, 30, 0), 60), Item("c", new DateTime(2026, 10, 26, 23, 30, 0), 20)],
                _Monday, 12);

            Assert.Multiple(() =>
            {
                Assert.That(placed.Select(p => (p.Item.Key, p.Row, p.Start, p.Lane)),
                    Is.EqualTo(new[] { ("a", 0, 10 * 60, 0), ("b", 0, (10 * 60) + 30, 1), ("c", 0, (11 * 60) + 30, 0) }));
            });
        }

        void Step_WhenMonthOrWeek_ShouldMoveByAMonthOrAWeek()
        {
            Assert.Multiple(() =>
            {
                Assert.That(PlanningAgendaRules.Step(PlanningView.Week, new DateOnly(2026, 10, 28), 1), Is.EqualTo(new DateOnly(2026, 11, 4)));
                Assert.That(PlanningAgendaRules.Step(PlanningView.Week, new DateOnly(2026, 10, 28), -1), Is.EqualTo(new DateOnly(2026, 10, 21)));
                Assert.That(PlanningAgendaRules.Step(PlanningView.Month, new DateOnly(2026, 10, 31), 1), Is.EqualTo(new DateOnly(2026, 11, 1)));
                Assert.That(PlanningAgendaRules.Step(PlanningView.Month, new DateOnly(2026, 1, 20), -1), Is.EqualTo(new DateOnly(2025, 12, 1)));
            });
        }

        void Monday_WhenTheDayIsASunday_ShouldGiveTheMondayBefore()
        {
            Assert.Multiple(() =>
            {
                Assert.That(PlanningAgendaRules.Monday(new DateOnly(2026, 11, 1)), Is.EqualTo(_Monday));
                Assert.That(PlanningAgendaRules.Monday(_Monday), Is.EqualTo(_Monday));
                Assert.That(PlanningAgendaRules.Monday(new DateOnly(2026, 10, 28)), Is.EqualTo(_Monday));
            });
        }

        void SlotStart_WhenTheMinuteIsInsideASlot_ShouldRoundDownToTheSlot()
        {
            Assert.Multiple(() =>
            {
                Assert.That(PlanningAgendaRules.SlotStart(_Monday, 0, 14 * 60 + 44, 30), Is.EqualTo(new DateTime(2026, 10, 26, 14, 30, 0)));
                Assert.That(PlanningAgendaRules.SlotStart(_Monday, 12, 5 * 60 + 10, 30), Is.EqualTo(new DateTime(2026, 10, 26, 17, 0, 0)));
                Assert.That(PlanningAgendaRules.SlotStart(_Monday, 12, 13 * 60, 60), Is.EqualTo(new DateTime(2026, 10, 27, 1, 0, 0)));
            });
        }

        void ParseSlot_WhenTheAddressIsValid_ShouldGiveTheDayAndTheTime()
        {
            Assert.Multiple(() =>
            {
                Assert.That(PlanningAgendaRules.ParseSlot("2026-10-27", "14:30"), Is.EqualTo(new PlanningSlot(new DateOnly(2026, 10, 27), new TimeOnly(14, 30))));
                Assert.That(PlanningAgendaRules.ParseSlot("2026-10-27", null), Is.EqualTo(new PlanningSlot(new DateOnly(2026, 10, 27), null)));
                Assert.That(PlanningAgendaRules.ParseSlot("2026-10-27", "25:99")?.Time, Is.Null);
            });
        }

        void ActionPlannerNew_WhenAnAgendaSlotIsGiven_ShouldAddTheDayAndTheTime()
        {
            Assert.Multiple(() =>
            {
                Assert.That(AppLinks.ActionPlannerNew(null, null, new DateOnly(2026, 10, 27), new TimeOnly(14, 30)), Is.EqualTo("/tools/action-planner/new?day=2026-10-27&hour=14:30"));
                Assert.That(AppLinks.ActionPlannerNew("dc1", null, new DateOnly(2026, 10, 27)), Does.EndWith("?dc=dc1&day=2026-10-27"));
                Assert.That(AppLinks.ActionPlannerNew(), Is.EqualTo("/tools/action-planner/new"));
            });
        }

        void ClickStep_WhenTheGridIsFinerThanHalfAnHour_ShouldBeHalfAnHour()
        {
            Assert.Multiple(() =>
            {
                Assert.That(PlanningAgendaRules.ClickStep(15), Is.EqualTo(30));
                Assert.That(PlanningAgendaRules.ClickStep(60), Is.EqualTo(60));
            });
        }

        void ParseSlot_WhenTheDayIsMissingOrInvalid_ShouldGiveNothing()
        {
            Assert.Multiple(() =>
            {
                Assert.That(PlanningAgendaRules.ParseSlot(null, "14:30"), Is.Null);
                Assert.That(PlanningAgendaRules.ParseSlot("demain", "14:30"), Is.Null);
            });
        }

        void BackupSchedule_WhenGivenADayAndATime_ShouldUseTheVzdumpFormat()
        {
            Assert.Multiple(() =>
            {
                Assert.That(PlanningAgendaRules.BackupSchedule(DayOfWeek.Tuesday, new TimeOnly(14, 30)), Is.EqualTo("tue 14:30"));
                Assert.That(PlanningAgendaRules.BackupSchedule(DayOfWeek.Sunday, new TimeOnly(1, 0)), Is.EqualTo("sun 01:00"));
            });
        }

        void Place_WhenOutsideTheWeek_ShouldDropThePassage()
        {
            var placed = PlanningAgendaRules.Place(
                [Item("before", new DateTime(2026, 10, 26, 9, 0, 0)), Item("after", new DateTime(2026, 11, 2, 12, 0, 0)), Item("in", new DateTime(2026, 11, 2, 11, 59, 0))],
                _Monday, 12);

            Assert.That(placed.Select(p => p.Item.Key), Is.EqualTo(new[] { "in" }));
        }

        void Place_WhenShortPassagesGetAMinimalWidth_ShouldNotStackThemOnOneLane()
        {
            var placed = PlanningAgendaRules.Place(
                [Item("a", new DateTime(2026, 10, 26, 22, 0, 0), 3), Item("b", new DateTime(2026, 10, 26, 22, 10, 0), 3)], _Monday, 12, minMinutes: 15);

            Assert.That(placed.Select(p => p.Lane), Is.EqualTo(new[] { 0, 1 }));
        }

        void AutoWindow_WhenPlaced_ShouldCoverFirstStartToLastEnd()
        {
            var placed = PlanningAgendaRules.Place(
                [Item("a", new DateTime(2026, 10, 26, 22, 0, 0), 60), Item("b", new DateTime(2026, 10, 27, 1, 10, 0), 60)], _Monday, 12);

            Assert.That(PlanningAgendaRules.AutoWindow(placed, 12) is { From: 10 * 60, To: 16 * 60 }, Is.True);
        }

        void RangeOf_WhenWeek_ShouldRunFromMondayToSunday()
        {
            var range = PlanningAgendaRules.RangeOf(PlanningView.Week, new DateOnly(2026, 10, 29));

            Assert.That(range, Is.EqualTo(new PlanningRange(_Monday, new DateOnly(2026, 11, 1))));
        }

        void Place_WhenAfterMidnightWithRowsStartingAtNoon_ShouldBelongToTheNightBefore()
        {
            var placed = PlanningAgendaRules.Place([Item("a", new DateTime(2026, 10, 27, 3, 0, 0))], _Monday, 12);

            Assert.That(placed.Select(p => (p.Row, p.Start)), Is.EqualTo(new[] { (0, 15 * 60) }), "03:00 mardi : la nuit du lundi, 15 h après midi");
        }
    }
}
