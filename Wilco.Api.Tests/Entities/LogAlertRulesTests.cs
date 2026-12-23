using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Pattern alerts of Logs: validation, pattern, triggering and simulation.</summary>
[TestFixture]
public sealed class LogAlertRulesTests
{
    private static readonly TimeSpan _Timeout = TimeSpan.FromMilliseconds(100);
    private static readonly DateTimeOffset _Now = new(2026, 11, 1, 14, 0, 0, TimeSpan.Zero);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("ShouldFire_WhenThresholdReachedInTheWindow_ShouldFireOnce", ShouldFire_WhenThresholdReachedInTheWindow_ShouldFireOnce),
            ("Simulate_WhenBurstsAreApart_ShouldCountEachBurstOnce", Simulate_WhenBurstsAreApart_ShouldCountEachBurstOnce),
            ("Matcher_WhenTextWithStars_ShouldMatchAnyTextInBetween", Matcher_WhenTextWithStars_ShouldMatchAnyTextInBetween),
            ("Matcher_WhenRegex_ShouldUseIt", Matcher_WhenRegex_ShouldUseIt),
            ("Problem_WhenRequestIsGood_ShouldBeNull", Problem_WhenRequestIsGood_ShouldBeNull),
            ("""Problem_WhenFieldIsWrong_ShouldSaySo ("", false, 5, 10)""", () => Problem_WhenFieldIsWrong_ShouldSaySo("", false, 5, 10)),
            ("""Problem_WhenFieldIsWrong_ShouldSaySo ("(unclosed", true, 5, 10)""", () => Problem_WhenFieldIsWrong_ShouldSaySo("(unclosed", true, 5, 10)),
            ("""Problem_WhenFieldIsWrong_ShouldSaySo ("x", false, 0, 10)""", () => Problem_WhenFieldIsWrong_ShouldSaySo("x", false, 0, 10)),
            ("""Problem_WhenFieldIsWrong_ShouldSaySo ("x", false, 5, 0)""", () => Problem_WhenFieldIsWrong_ShouldSaySo("x", false, 5, 0)),
            ("Problem_WhenASourceIsAVm_ShouldRefuseIt", Problem_WhenASourceIsAVm_ShouldRefuseIt));

        void ShouldFire_WhenThresholdReachedInTheWindow_ShouldFireOnce()
        {
            DateTimeOffset[] times = [_Now.AddMinutes(-9), _Now.AddMinutes(-5), _Now.AddMinutes(-1)];

            Assert.Multiple(() =>
            {
                Assert.That(LogAlertRules.ShouldFire(times, 3, 10, null, _Now), Is.True);
                Assert.That(LogAlertRules.ShouldFire(times, 4, 10, null, _Now), Is.False);
                Assert.That(LogAlertRules.ShouldFire(times, 3, 10, _Now.AddMinutes(-5), _Now), Is.False);
                Assert.That(LogAlertRules.ShouldFire(times, 3, 5, null, _Now), Is.False);
            });
        }

        void Simulate_WhenBurstsAreApart_ShouldCountEachBurstOnce()
        {
            var times = new List<DateTimeOffset>();
            for (var i = 0; i < 6; i++)
            {
                times.Add(_Now.AddHours(-5).AddMinutes(i));
                times.Add(_Now.AddHours(-1).AddMinutes(i));
            }

            var fired = LogAlertRules.Simulate(times, 5, 10);

            Assert.That(fired, Is.EqualTo(new[] { _Now.AddHours(-5).AddMinutes(4), _Now.AddHours(-1).AddMinutes(4) }));
        }

        void Matcher_WhenTextWithStars_ShouldMatchAnyTextInBetween()
        {
            var match = LogAlertRules.Matcher("authentication failure; rhost=* user=*", false, _Timeout);

            Assert.Multiple(() =>
            {
                Assert.That(match("pvedaemon[1]: Authentication failure; rhost=10.0.0.1 user=root@pam msg=x"), Is.True);
                Assert.That(match("authentication ok"), Is.False);
                Assert.That(LogAlertRules.Matcher("a.c", false, _Timeout)("abc"), Is.False);
            });
        }

        void Matcher_WhenRegex_ShouldUseIt()
        {
            Assert.Multiple(() =>
            {
                Assert.That(LogAlertRules.Matcher(@"error \d+", true, _Timeout)("ERROR 42"), Is.True);
                Assert.That(LogAlertRules.Matcher("(bad", true, _Timeout)("(bad"), Is.False);
            });
        }

        void Problem_WhenRequestIsGood_ShouldBeNull() =>
            Assert.That(LogAlertRules.Problem(new LogAlertRequest { Pattern = "Connection refused", Sources = ["n|dc1|pve-1"] }, _Timeout), Is.Null);

        void Problem_WhenFieldIsWrong_ShouldSaySo(string pattern, bool regex, int threshold, int minutes) =>
            Assert.That(LogAlertRules.Problem(new LogAlertRequest { Pattern = pattern, IsRegex = regex, Threshold = threshold, Minutes = minutes }, _Timeout),
                Does.StartWith(pattern == "" ? "Motif vide ou trop long" : regex ? "Expression régulière invalide" : threshold == 0 ? "Seuil : de 1 à 1000 lignes." : "Fenêtre : de 1 à 1440 minutes."));

        void Problem_WhenASourceIsAVm_ShouldRefuseIt() =>
            Assert.That(LogAlertRules.Problem(new LogAlertRequest { Pattern = "x", Sources = ["v|dc1|101"] }, _Timeout), Does.StartWith("Une alerte lit les nœuds seuls : retirez les VM et les conten"));
    }

    [TestCase("erreur\u202Edisque")]
    [TestCase("erreur\u200Bdisque")]
    public void Problem_WhenThePatternHasAnInvisibleOrDirectionCharacter_ShouldRefuseIt(string pattern) =>
        Assert.That(LogAlertRules.Problem(new LogAlertRequest { Pattern = pattern }, _Timeout), Does.Contain("invisible"));

    [Test]
    public void Matcher_WhenTheRegexKeepsTimingOut_ShouldStopTryingAfterAFewLines()
    {
        var match = LogAlertRules.Matcher("^(a|aa)+$", true, TimeSpan.FromMilliseconds(1));
        var slow = new string('a', 5000) + "!";

        for (var i = 0; i < LogAlertRules.MaxRegexTimeouts; i++)
            Assert.That(match(slow), Is.False);

        Assert.That(match("aaa"), Is.False, "le motif trop lent n'est plus essayé");
    }
}
