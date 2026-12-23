using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class OperationNumberTests
{
    private static readonly OperationCode _Reboot = new(OperationObjects.Vm, 13);

    [TestCase("26a 42", "/operations/26A-42")]
    [TestCase("26A-42", "/operations/26A-42")]
    [TestCase("  26B42 ", "/operations/26B-42")]
    [TestCase("26942", null)]
    [TestCase("compta2", null)]
    [TestCase("", null)]
    public void PagePath_WhenTextIsAnOperationNumber_ShouldGiveItsPage(string text, string? expected) =>
        Assert.That(OperationNumber.PagePath(text), Is.EqualTo(expected));

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("TryParse_WhenNotAFullNumber_ShouldReturnFalse", TryParse_WhenNotAFullNumber_ShouldReturnFalse),
            ("SearchKey_WhenText_ShouldNormalizeANumberOrReturnNull", SearchKey_WhenText_ShouldNormalizeANumberOrReturnNull),
            ("SearchKey_WhenSpaceOrNoDash_ShouldStillFindTheShortForm", SearchKey_WhenSpaceOrNoDash_ShouldStillFindTheShortForm),
            ("TryParse_WhenFullNumber_ShouldReadEveryPart", TryParse_WhenFullNumber_ShouldReadEveryPart),
            ("LocalOf_WhenTimestampIsTheLastNightOfTheMonth_ShouldGiveTheLocalMonthOfThatSameInstant", LocalOf_WhenTimestampIsTheLastNightOfTheMonth_ShouldGiveTheLocalMonthOfThatSameInstant),
            ("Matches_WhenShortOrFullKey_ShouldMatchTheEndOrTheWholeNumber", Matches_WhenShortOrFullKey_ShouldMatchTheEndOrTheWholeNumber),
            ("ToString_WhenOutsideAnyDatacenterOrLargeNumbers_ShouldTakeTheDigitsItNeeds", ToString_WhenOutsideAnyDatacenterOrLargeNumbers_ShouldTakeTheDigitsItNeeds),
            ("ToString_WhenOctober2026_ShouldWriteTheMonthInHexadecimal", ToString_WhenOctober2026_ShouldWriteTheMonthInHexadecimal),
            ("SortKey_WhenNumbers_ShouldOrderByYearMonthThenSequence", SortKey_WhenNumbers_ShouldOrderByYearMonthThenSequence),
            ("""Short_WhenMonth_ShouldUseOneHexadecimalDigit (1, "1")""", () => Short_WhenMonth_ShouldUseOneHexadecimalDigit(1, "1")),
            ("""Short_WhenMonth_ShouldUseOneHexadecimalDigit (9, "9")""", () => Short_WhenMonth_ShouldUseOneHexadecimalDigit(9, "9")),
            ("""Short_WhenMonth_ShouldUseOneHexadecimalDigit (11, "B")""", () => Short_WhenMonth_ShouldUseOneHexadecimalDigit(11, "B")),
            ("""Short_WhenMonth_ShouldUseOneHexadecimalDigit (12, "C")""", () => Short_WhenMonth_ShouldUseOneHexadecimalDigit(12, "C")),
            ("CounterKey_WhenMonth_ShouldBeYearDashMonth", CounterKey_WhenMonth_ShouldBeYearDashMonth));

        void TryParse_WhenNotAFullNumber_ShouldReturnFalse()
        {
            string?[] table =
            [
                null,
                "",
                "26A-42",
                "1113.26A-42",
                "11131.26D-42",
                "11131.260-42",
                "11131.26A-0",
                "01131.26A-4",
                "11131.26A42",
            ];
            var fautes = new List<string>();
            foreach (var text in table)
                try { TryParse_WhenNotAFullNumber_ShouldReturnFalseCas(text); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"{text} : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void SearchKey_WhenText_ShouldNormalizeANumberOrReturnNull()
        {
            (string text, string? expected)[] table =
            [
                ("26A-42", "26A-42"),
                (" 26a-42 ", "26A-42"),
                ("26A-042", "26A-42"),
                ("11131.26A-42", "11131.26A-42"),
                ("compta2", null),
                ("26A-0", null),
                ("", null),
            ];
            var fautes = new List<string>();
            foreach (var (text, expected) in table)
                try { SearchKey_WhenText_ShouldNormalizeANumberOrReturnNullCas(text, expected); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({text}, {expected}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void SearchKey_WhenSpaceOrNoDash_ShouldStillFindTheShortForm()
        {
            (string text, string? expected)[] table =
            [
                ("26A 5", "26A-5"),
                ("26A5", "26A-5"),
                ("26a5", "26A-5"),
                ("26a - 5", "26A-5"),
                ("269 5", "269-5"),
                ("2695", null),
            ];
            var fautes = new List<string>();
            foreach (var (text, expected) in table)
                try { SearchKey_WhenSpaceOrNoDash_ShouldStillFindTheShortFormCas(text, expected); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({text}, {expected}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void TryParse_WhenFullNumber_ShouldReadEveryPart()
        {
            var ok = OperationNumber.TryParse(" 111312.26a-42 ", out var number);

            Assert.Multiple(() =>
            {
                Assert.That(ok, Is.True);
                Assert.That(number.Code, Is.EqualTo(_Reboot));
                Assert.That(number.Datacenter, Is.EqualTo(12));
                Assert.That(number.Year, Is.EqualTo(26));
                Assert.That(number.Month, Is.EqualTo(10));
                Assert.That(number.Sequence, Is.EqualTo(42));
                Assert.That(number.ToString(), Is.EqualTo("111312.26A-42"));
            });
        }

        void LocalOf_WhenTimestampIsTheLastNightOfTheMonth_ShouldGiveTheLocalMonthOfThatSameInstant()
        {
            // 31/10 23:30 UTC = November 1st 00:30 in Paris (UTC+1): a single reading of the time, the number is from November (B).
            var paris = TimeZoneInfo.CreateCustomTimeZone("Paris-hiver", TimeSpan.FromHours(1), "Paris", "Paris");
            var timestamp = new DateTimeOffset(2026, 10, 31, 23, 30, 0, TimeSpan.Zero);

            var local = OperationNumber.LocalOf(timestamp, paris);
            var number = OperationNumber.Create(new OperationCode(OperationObjects.Vm, 13), 1, local, 1);

            Assert.Multiple(() =>
            {
                Assert.That(local.UtcDateTime, Is.EqualTo(timestamp.UtcDateTime), "le même instant");
                Assert.That(number.Short, Is.EqualTo("26B-1"));
            });
        }

        void Matches_WhenShortOrFullKey_ShouldMatchTheEndOrTheWholeNumber()
        {
            Assert.Multiple(() =>
            {
                Assert.That(OperationNumber.Matches("11131.26A-42", "26A-42"), Is.True);
                Assert.That(OperationNumber.Matches("11131.26A-42", "11131.26A-42"), Is.True);
                Assert.That(OperationNumber.Matches("11131.26A-142", "26A-42"), Is.False);
                Assert.That(OperationNumber.Matches(null, "26A-42"), Is.False);
            });
        }

        void ToString_WhenOutsideAnyDatacenterOrLargeNumbers_ShouldTakeTheDigitsItNeeds()
        {
            var code = new OperationCode(OperationObjects.Setting, 51);

            Assert.Multiple(() =>
            {
                Assert.That(OperationNumber.Create(code, 0, new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero), 1).ToString(), Is.EqualTo("94510.26A-1"));
                Assert.That(OperationNumber.Create(_Reboot, 12, new DateTimeOffset(2026, 9, 1, 0, 0, 0, TimeSpan.Zero), 12345).ToString(),
                    Is.EqualTo("111312.269-12345"));
            });
        }

        void ToString_WhenOctober2026_ShouldWriteTheMonthInHexadecimal()
        {
            var number = OperationNumber.Create(_Reboot, 1, new DateTimeOffset(2026, 10, 17, 22, 41, 0, TimeSpan.FromHours(2)), 42);

            Assert.Multiple(() =>
            {
                Assert.That(number.ToString(), Is.EqualTo("11131.26A-42"));
                Assert.That(number.Short, Is.EqualTo("26A-42"));
            });
        }

        void SortKey_WhenNumbers_ShouldOrderByYearMonthThenSequence()
        {
            string?[] numbers = ["11131.26A-42", "11131.26A-5", "21971.269-99", null, "11131.271-1"];

            var sorted = numbers.OrderBy(OperationNumber.SortKey).ToArray();

            Assert.That(sorted, Is.EqualTo(new[] { null, "21971.269-99", "11131.26A-5", "11131.26A-42", "11131.271-1" }), "texte : -42 avant -5");
        }

        void Short_WhenMonth_ShouldUseOneHexadecimalDigit(int month, string expected)
        {
            var number = OperationNumber.Create(_Reboot, 0, new DateTimeOffset(2027, month, 1, 0, 0, 0, TimeSpan.Zero), 7);

            Assert.That(number.Short, Is.EqualTo($"27{expected}-7"));
        }

        void CounterKey_WhenMonth_ShouldBeYearDashMonth()
        {
            Assert.That(OperationNumber.CounterKey(2026, 3), Is.EqualTo("2026-03"));
        }
    }

    private static void TryParse_WhenNotAFullNumber_ShouldReturnFalseCas(string? text)
    {
        Assert.That(OperationNumber.TryParse(text, out _), Is.False);
    }

    private static void SearchKey_WhenText_ShouldNormalizeANumberOrReturnNullCas(string text, string? expected)
    {
        Assert.That(OperationNumber.SearchKey(text), Is.EqualTo(expected));
    }

    private static void SearchKey_WhenSpaceOrNoDash_ShouldStillFindTheShortFormCas(string text, string? expected)
    {
        // Without a separator, a month as a digit would turn a VMID ("2695") into a number: only a month as a letter is read without dash or space.
        Assert.That(OperationNumber.SearchKey(text), Is.EqualTo(expected));
    }
}
