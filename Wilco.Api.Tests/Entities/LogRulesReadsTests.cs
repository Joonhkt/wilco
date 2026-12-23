using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Logs: outcome of reading a VM, pattern from the Top 5 to the search, alert offered only on a pattern seen on a node; audit period.</summary>
[TestFixture]
public sealed class LogRulesReadsTests
{
    private static GuestCommandResultDto Result(int? exit, string output, bool timedOut = false) =>
        new() { Target = "VM 100 a", ExitCode = exit, Output = output, TimedOut = timedOut, Seconds = 30 };

    [Test]
    public void VmReadOutcome_WhenTimedOut_ShouldBeError() =>
        Assert.That(LogRules.VmReadOutcome(Result(124, "", timedOut: true), "vm-win1"), Is.EqualTo("trop lente : plus de 30 s, les autres sources s'affichent"));

    [Test]
    public void VmReadOutcome_WhenNonZeroExitAndEmpty_ShouldBeError() =>
        Assert.That(LogRules.VmReadOutcome(Result(1, ""), "vm-win1"), Does.Contain("vm-win1").And.Contain("1"));

    [Test]
    public void ReasonBesideSource_WhenReasonStartsWithTheSourceName_ShouldNotRepeatIt() =>
        Assert.That((LogRules.ReasonBesideSource("t-vm : lecture en échec (code 1)", "t-vm"), LogRules.ReasonBesideSource("trop lente", "t-vm")),
            Is.EqualTo(("lecture en échec (code 1)", "trop lente")));

    [Test]
    public void ReasonBesideSource_WhenReasonStartsWithTheRealPlaceAndName_ShouldNotRepeatTheVm() =>
        Assert.That((LogRules.ReasonBesideSource("VM 216 vm-win1 : agent QEMU absent", "vm-win1"), LogRules.ReasonBesideSource("CT 105 web : lecture en échec (code 1)", "web"),
                LogRules.ReasonBesideSource("VM 216 autre : agent QEMU absent", "vm-win1")),
            Is.EqualTo(("agent QEMU absent", "lecture en échec (code 1)", "VM 216 autre : agent QEMU absent")));

    [Test]
    public void VmReadOutcome_WhenZeroExitAndEmpty_ShouldBeNoLine() =>
        Assert.That(LogRules.VmReadOutcome(Result(0, ""), "vm-win1"), Is.Null);

    [Test]
    public void LiteralOf_WhenPieceStartsWithClosingParenthesis_ShouldTrimIt() =>
        Assert.That(LogRules.LiteralOf("Application Windows-SPP (id *) Échec de l'activation du produit"), Is.EqualTo("\"Échec de l'activation du produit\""));

    [Test]
    public void LiteralOf_WhenPieceHasSpaces_ShouldQuote() =>
        Assert.That(LogRules.LiteralOf("pam_unix(sshd:auth): authentication failure; rhost=*"), Is.EqualTo("\"pam_unix(sshd:auth): authentication failure; rhost=\""));

    [Test]
    public void CanAlert_WhenPatternOnlyInVmLines_ShouldBeFalse() =>
        Assert.That(LogRules.CanAlert("slui", [Line(LogRules.SourceId(LogSourceKind.Vm, "dc1", "", 100), "slui.exe failed")]), Is.False);

    [Test]
    public void CanAlert_WhenPatternInNodeLine_ShouldBeTrue() =>
        Assert.That(LogRules.CanAlert("SLUI", [
            Line(LogRules.SourceId(LogSourceKind.Vm, "dc1", "", 100), "other"),
            Line(LogRules.SourceId(LogSourceKind.Node, "dc1", "pve1"), "slui started")
        ]), Is.True);

    [Test]
    public void LastDays_WhenOneDay_ShouldStartTwentyFourHoursAgo()
    {
        var now = new DateTimeOffset(2026, 11, 3, 14, 37, 0, TimeSpan.FromHours(1));
        Assert.That(AuditPeriod.LastDays(now, 1), Is.EqualTo(now.AddHours(-24)));
    }

    private static LogLineDto Line(string sourceId, string message) => new() { At = DateTimeOffset.UnixEpoch, SourceId = sourceId, Level = LogLineLevel.Error, Host = "h", Message = message };
}
