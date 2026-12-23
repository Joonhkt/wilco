using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     "Back up the host" step of the maintenance job, with a simulated host backup: copy made by the existing path, step succeeded as
///     "not needed" without attempting anything, failure that asks the question (retry, or continue without a backup, audited).
/// </summary>
[TestFixture]
public sealed class MaintenanceHostBackupStepTests
{
    private static readonly AppUser _User = new("ops@example.com", "ops@example.com", [], null, null);
    private IHostBackupService _Backups = null!;
    private IAuditService _Audit = null!;

    [SetUp]
    public void SetUp()
    {
        _Backups = Substitute.For<IHostBackupService>();
        _Audit = Substitute.For<IAuditService>();
        _Backups.GetAsync("dc1", "pve1", Arg.Any<CancellationToken>()).Returns(new HostBackupDto { Node = "pve1", PbsName = "pbs-01" });
    }

    [Test]
    public async Task AllRules()
    {
        await Scenarios.RunEachAsync(
            SetUp,
            null,
            ("Step_WhenTheBackupIsNeeded_ShouldCopyThroughTheHostBackupService", Step_WhenTheBackupIsNeeded_ShouldCopyThroughTheHostBackupService),
            ("Step_WhenNothingToUpdate_ShouldEndWithItsReasonWithoutReadingNorCopying", Step_WhenNothingToUpdate_ShouldEndWithItsReasonWithoutReadingNorCopying),
            ("Step_WhenARecentCopyExists_ShouldEndWithItsTimeWithoutCopying", Step_WhenARecentCopyExists_ShouldEndWithItsTimeWithoutCopying),
            ("Step_WhenTheCopyFailsThenSucceeds_ShouldRetryOnRequest", Step_WhenTheCopyFailsThenSucceeds_ShouldRetryOnRequest),
            ("Step_WhenTheCopyFailsAndThePersonContinues_ShouldAuditAndWarn", Step_WhenTheCopyFailsAndThePersonContinues_ShouldAuditAndWarn),
            ("Step_WhenAnotherPersonAnswersContinue_ShouldAuditAndWarnUnderTheirName", Step_WhenAnotherPersonAnswersContinue_ShouldAuditAndWarnUnderTheirName));
    }

    private async Task Step_WhenTheBackupIsNeeded_ShouldCopyThroughTheHostBackupService()
    {
        _Backups.BackupAsync("dc1", "pve1", _User, Arg.Any<CancellationToken>()).Returns(new HostBackupDto { Node = "pve1", PbsName = "pbs-01" });
        var (context, messages, _) = Context();

        await RunAsync(context, 12);

        await _Backups.Received(1).BackupAsync("dc1", "pve1", _User, Arg.Any<CancellationToken>());
        Assert.That(messages[^1], Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.MaintenanceHostBackup_Done, "pbs-01")));
        Assert.That(context.Warning, Is.Null);
    }

    private async Task Step_WhenNothingToUpdate_ShouldEndWithItsReasonWithoutReadingNorCopying()
    {
        var (context, messages, _) = Context();

        await RunAsync(context, 0);

        Assert.That(messages[^1], Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.MaintenanceHostBackup_NotNeeded, Messages.MaintenanceHostBackup_NothingToUpdate)));
        await _Backups.DidNotReceiveWithAnyArgs().GetAsync(default!, default!, default);
        await _Backups.DidNotReceiveWithAnyArgs().BackupAsync(default!, default!, default!, default);
    }

    private async Task Step_WhenARecentCopyExists_ShouldEndWithItsTimeWithoutCopying()
    {
        _Backups.GetAsync("dc1", "pve1", Arg.Any<CancellationToken>()).Returns(new HostBackupDto
        {
            Node = "pve1", PbsName = "pbs-01", Copies = [new HostBackupCopyDto { Time = DateTimeOffset.UtcNow.AddHours(-2) }]
        });
        var (context, messages, _) = Context();

        await RunAsync(context, 12);

        Assert.That(messages[^1], Does.StartWith(string.Format(CultureInfo.CurrentCulture, Messages.MaintenanceHostBackup_NotNeeded, "")));
        await _Backups.DidNotReceiveWithAnyArgs().BackupAsync(default!, default!, default!, default);
    }

    private async Task Step_WhenTheCopyFailsThenSucceeds_ShouldRetryOnRequest()
    {
        _Backups.BackupAsync("dc1", "pve1", _User, Arg.Any<CancellationToken>())
            .Returns(_ => throw ApiException.ConnectorUnavailable("PBS injoignable"), _ => new HostBackupDto { Node = "pve1", PbsName = "pbs-01" });
        var asked = new List<JobManualAction>();
        var (context, _, _) = Context(action =>
        {
            asked.Add(action);
            return MaintenanceHostBackupRules.Retry;
        });

        await RunAsync(context, 12);

        Assert.That(asked, Has.Count.EqualTo(1));
        Assert.That(asked[0].Instruction, Does.Contain("PBS injoignable"));
        Assert.That(asked[0].Choices.Select(c => c.Id), Is.EqualTo(new[] { MaintenanceHostBackupRules.Retry, MaintenanceHostBackupRules.Continue }));
        await _Backups.Received(2).BackupAsync("dc1", "pve1", _User, Arg.Any<CancellationToken>());
        await _Audit.DidNotReceiveWithAnyArgs().LogAsync(default!, default!, default!, default!);
    }

    private async Task Step_WhenTheCopyFailsAndThePersonContinues_ShouldAuditAndWarn()
    {
        _Backups.BackupAsync("dc1", "pve1", _User, Arg.Any<CancellationToken>()).Returns<HostBackupDto>(_ => throw ApiException.ConnectorUnavailable("PBS injoignable"));
        var (context, _, _) = Context(_ => MaintenanceHostBackupRules.Continue);

        await RunAsync(context, 12);

        await _Audit.Received(1).LogAsync(_User, AuditActions.NodeHostBackupWaived, AuditEntityTypes.Node, "pve1", Arg.Any<AuditContext>());
        Assert.That(context.Warning, Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.MaintenanceHostBackup_Waived, _User.Email, "PBS injoignable")));
    }

    private async Task Step_WhenAnotherPersonAnswersContinue_ShouldAuditAndWarnUnderTheirName()
    {
        var other = new AppUser("user:bob", "bob@example.com", [], null, "corr-2");
        _Backups.BackupAsync("dc1", "pve1", _User, Arg.Any<CancellationToken>()).Returns<HostBackupDto>(_ => throw ApiException.ConnectorUnavailable("PBS injoignable"));
        JobStepContext? asked = null;
        var (context, _, _) = Context(_ =>
        {
            // Like the job engine: the answer arrives with the person who gave it.
            asked!.AnsweredBy = other;
            return MaintenanceHostBackupRules.Continue;
        });
        asked = context;

        await RunAsync(context, 12);

        await _Audit.Received(1).LogAsync(other, AuditActions.NodeHostBackupWaived, AuditEntityTypes.Node, "pve1", Arg.Any<AuditContext>());
        Assert.That(context.Warning, Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.MaintenanceHostBackup_Waived, other.Email, "PBS injoignable")));
    }

    private Task<string?> RunAsync(JobStepContext context, int? packages)
    {
        var step = new MaintenanceHostBackupStep(_Backups, CatalogSettings.With((MaintenanceSettings.HostBackupFreshHours, 24)), _Audit, TimeProvider.System)
            .Step(TestData.Datacenter(), "pve1", _User, _ => Task.FromResult(packages));
        return step.Run!(context, CancellationToken.None);
    }

    private static (JobStepContext Context, List<string> Messages, List<string> Output) Context(Func<JobManualAction, string>? answer = null)
    {
        var messages = new List<string>();
        var output = new List<string>();
        var context = new JobStepContext("job1", 0, message =>
        {
            messages.Add(message);
            return Task.CompletedTask;
        }, lines =>
        {
            output.AddRange(lines);
            return Task.CompletedTask;
        }, ask: answer is null ? null : action => Task.FromResult(answer(action)));
        return (context, messages, output);
    }
}
