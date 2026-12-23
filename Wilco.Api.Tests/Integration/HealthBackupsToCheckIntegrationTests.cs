using Entities.Models;
using Entities.Services;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Health: a VM that Reports › Backups marks "to check" (only copy on a shared storage with no proven owner) is never
///     silently counted as backed up: an orange dot "N VMs to check", with "Back up now" (FakePve + PostgreSQL).
/// </summary>
[TestFixture]
[Category("Integration")]
public sealed class HealthBackupsToCheckIntegrationTests
{
    [Test]
    public async Task Health_WhenTheBackupsReportHasAVmToCheck_ShouldRaiseOneWarningWithTheBackupGesture()
    {
        var report = new BackupsReportDto();
        var reports = Substitute.For<IBackupsReportService>();
        reports.GetAsync(Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(_ => Task.FromResult(report));
        await using var factory = new ApiFactory(extraServices: s => s.AddSingleton(reports));
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);

        // First pass without "to check": a VM already reported without a backup or late is not listed twice.
        var before = (await client.PostDataAsync<HealthReportDto>($"/api/health/{dc.Id}/refresh")).Sections.Single(s => s.Id == dc.Id);
        var cited = before.Findings.Where(f => f.Check is HealthCheckIds.BackupsMissing or HealthCheckIds.BackupsLate).SelectMany(f => f.Items).Select(i => i.Label).ToHashSet();
        var vm = (await client.GetDataAsync<DashboardDto>($"/api/dashboard?datacenterId={dc.Id}&refresh=true")).Guests
            .First(g => g is { IsTemplate: false, IsRunning: true } && !cited.Any(c => c.Contains(g.Name, StringComparison.Ordinal)));
        report = new BackupsReportDto { UncertainOwner = [new BackupUncertainGuestDto(dc.Id, dc.Name, vm.VmId, vm.Name, DateTimeOffset.UtcNow.AddHours(-2))] };

        var after = (await client.PostDataAsync<HealthReportDto>($"/api/health/{dc.Id}/refresh")).Sections.Single(s => s.Id == dc.Id);
        var toCheck = after.Findings.Where(f => f.Check == HealthCheckIds.BackupsToCheck).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(before.Findings.Where(f => f.Check == HealthCheckIds.BackupsToCheck), Is.Empty);
            Assert.That(toCheck, Has.Count.EqualTo(1));
            Assert.That(toCheck.SingleOrDefault()?.Severity, Is.EqualTo(HealthSeverity.Warning));
            Assert.That(toCheck.SingleOrDefault()?.Title, Is.EqualTo(BackupProtectionRules.ToCheckText(1)));
            Assert.That(toCheck.SingleOrDefault()?.Items.Select(i => i.Label), Has.Some.Contains(vm.Name));
            Assert.That(HealthSolutionRules.SettleOf(HealthCheckIds.BackupsToCheck, toCheck.SingleOrDefault()?.Items), Is.Not.EqualTo(HealthSolutionRules.Settle),
                "action directe : le verbe de la sauvegarde, pas « Régler »");
        });
    }
}
