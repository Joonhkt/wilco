using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class ClientOsSupportTests
{
    private static readonly DateTimeOffset _Now = new(2026, 11, 1, 10, 0, 0, TimeSpan.Zero);

    private static ClientVmDto Vm(int id, string name, OsSupportDto? support, string? os = "Debian 11") =>
        new() { VmId = id, Name = name, Status = "running", OsLabel = os, OsSupport = support };

    private static OsSupportDto Ended() => new(OsSupportState.Ended, new DateOnly(2026, 8, 31), null);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Build_WhenSomeVmsAreRiskyOrOutOfSupport_ShouldCountAndListOnlyThose", Build_WhenSomeVmsAreRiskyOrOutOfSupport_ShouldCountAndListOnlyThose),
            ("Build_WhenAlertsAreListed_ShouldPlaceOsEndedWithTheChecks", Build_WhenAlertsAreListed_ShouldPlaceOsEndedWithTheChecks),
            ("Level_WhenNothingIsRead_ShouldBeUnknownAndWhenAllIsFine_ShouldBeOk", Level_WhenNothingIsRead_ShouldBeUnknownAndWhenAllIsFine_ShouldBeOk),
            ("Alerts_WhenTheSystemIsOutOfSupport_ShouldRaiseOneAlertPerVm", Alerts_WhenTheSystemIsOutOfSupport_ShouldRaiseOneAlertPerVm),
            ("BannerLines_WhenOsEnded_ShouldCarrySentenceForTheClient", BannerLines_WhenOsEnded_ShouldCarrySentenceForTheClient));

        void Build_WhenSomeVmsAreRiskyOrOutOfSupport_ShouldCountAndListOnlyThose()
        {
            var vms = new[] { Vm(1, "acme-web", Ended()), Vm(2, "acme-db", null), Vm(3, "acme-app", null), Vm(4, "acme-new", null) };
            var risks = new Dictionary<int, GuestRiskDto>
            {
                [1] = new(true, SoftwareRisk.High, false), [2] = new(true, SoftwareRisk.Critical, true), [3] = new(true, SoftwareRisk.Medium, false)
            };

            var failles = ClientFaillesRules.Build(vms, risks, canOpenReport: false)!;

            Assert.Multiple(() =>
            {
                Assert.That((failles.Critical, failles.Exploited, failles.EndOfSupport, failles.Read), Is.EqualTo((1, 1, 1, 3)));
                Assert.That(failles.Vms.Select(v => v.Name), Is.EqualTo(new[] { "acme-db", "acme-web" }), "attaquée d'abord, les autres VM ne sont pas listées");
                Assert.That(failles.CanOpenReport, Is.False);
                Assert.That(ClientFaillesRules.Level(failles), Is.EqualTo(ClientCheckLevel.Critical));
            });
        }

        void Build_WhenAlertsAreListed_ShouldPlaceOsEndedWithTheChecks()
        {
            var client = new ClientSummaryDto
            {
                Code = "acme", Name = "Acme", DatacenterId = "dc", Alerts = ClientRules.Alerts([Vm(1, "acme-web", Ended())], [], _Now, 7)
            };

            var item = ClientAlertsBoard.Build([client], 30, 7, _Now).Single();

            Assert.Multiple(() =>
            {
                Assert.That(item.Kind, Is.EqualTo("OsEnded"));
                Assert.That(item.Subject, Is.EqualTo("acme-web"));
                Assert.That(item.Tab, Is.EqualTo(ClientAlertsBoard.SynthesisTab));
            });
        }

        void Level_WhenNothingIsRead_ShouldBeUnknownAndWhenAllIsFine_ShouldBeOk()
        {
            var vm = new[] { Vm(1, "acme-web", null) };

            Assert.Multiple(() =>
            {
                Assert.That(ClientFaillesRules.Level(ClientFaillesRules.Build(vm, new Dictionary<int, GuestRiskDto>(), true)!), Is.EqualTo(ClientCheckLevel.Unknown));
                Assert.That(ClientFaillesRules.Level(ClientFaillesRules.Build(vm, new Dictionary<int, GuestRiskDto> { [1] = new(true, SoftwareRisk.Low, false) }, true)!),
                    Is.EqualTo(ClientCheckLevel.Ok));
                Assert.That(ClientFaillesRules.Build([], new Dictionary<int, GuestRiskDto>(), true), Is.Null);
            });
        }

        void Alerts_WhenTheSystemIsOutOfSupport_ShouldRaiseOneAlertPerVm()
        {
            var vms = new[] { Vm(1, "acme-web", Ended()), Vm(2, "acme-db", new OsSupportDto(OsSupportState.EndingSoon, new DateOnly(2026, 12, 1), 30)), Vm(3, "acme-ok", null) };

            var alerts = ClientRules.Alerts(vms, [], _Now, 7).Where(a => a.Kind == ClientAlertKind.OsEnded).ToList();

            Assert.Multiple(() =>
            {
                Assert.That(alerts.Select(a => a.VmId), Is.EqualTo(new int?[] { 1 }), "fin proche : pas d'alerte, seulement le système fini");
                Assert.That(alerts[0].Message, Does.StartWith("Debian 11 : "));
            });
        }

        void BannerLines_WhenOsEnded_ShouldCarrySentenceForTheClient()
        {
            var alert = ClientRules.Alerts([Vm(1, "acme-web", Ended())], [], _Now, 7).Single();

            var line = ClientOperatorRules.BannerLines([], [alert], "acme").Single();

            Assert.Multiple(() =>
            {
                Assert.That(line.Key, Is.EqualTo("os"));
                Assert.That(line.Saying, Is.EqualTo("Le système de votre serveur n'est plus mis à jour ; nous proposons de le remplacer."));
            });
        }
    }
}
