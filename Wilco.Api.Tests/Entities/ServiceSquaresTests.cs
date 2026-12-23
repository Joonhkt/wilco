using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class ServiceSquaresTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Squares_WhenACardListsServices_ShouldGiveOneSquarePerVmWithItsPortsInOrder", Squares_WhenACardListsServices_ShouldGiveOneSquarePerVmWithItsPortsInOrder),
            ("Squares_WhenTheSameVmIdIsOnTwoDatacenters_ShouldKeepTwoSquares", Squares_WhenTheSameVmIdIsOnTwoDatacenters_ShouldKeepTwoSquares),
            ("Squares_WhenAServiceIsToReview_ShouldFlagItsSquare", Squares_WhenAServiceIsToReview_ShouldFlagItsSquare),
            ("""Matches_WhenSearchNamesTheVmOrTheService_ShouldKeepIt ("SQL-04")""", () => Matches_WhenSearchNamesTheVmOrTheService_ShouldKeepIt("SQL-04")),
            ("""Matches_WhenSearchNamesTheVmOrTheService_ShouldKeepIt ("10.0.0.4")""", () => Matches_WhenSearchNamesTheVmOrTheService_ShouldKeepIt("10.0.0.4")),
            ("""Matches_WhenSearchNamesTheVmOrTheService_ShouldKeepIt ("1433")""", () => Matches_WhenSearchNamesTheVmOrTheService_ShouldKeepIt("1433")),
            ("""Matches_WhenSearchNamesTheVmOrTheService_ShouldKeepIt ("server")""", () => Matches_WhenSearchNamesTheVmOrTheService_ShouldKeepIt("server")),
            ("""Matches_WhenSearchNamesTheVmOrTheService_ShouldKeepIt ("ventes")""", () => Matches_WhenSearchNamesTheVmOrTheService_ShouldKeepIt("ventes")),
            ("""Matches_WhenSearchNamesTheVmOrTheService_ShouldKeepIt ("mssql")""", () => Matches_WhenSearchNamesTheVmOrTheService_ShouldKeepIt("mssql")),
            ("Reach_WhenOneServiceIsExposed_ShouldBeInternet", Reach_WhenOneServiceIsExposed_ShouldBeInternet),
            ("Reach_WhenListeningEverywhere_ShouldBeNetwork", Reach_WhenListeningEverywhere_ShouldBeNetwork),
            ("Reach_WhenBoundToOneAddress_ShouldBeLocal", Reach_WhenBoundToOneAddress_ShouldBeLocal),
            ("""Matches_WhenSearchIsEmpty_ShouldKeepEverything ("")""", () => Matches_WhenSearchIsEmpty_ShouldKeepEverything("")),
            ("""Matches_WhenSearchIsEmpty_ShouldKeepEverything ("  ")""", () => Matches_WhenSearchIsEmpty_ShouldKeepEverything("  ")),
            ("Matches_WhenSearchIsEmpty_ShouldKeepEverything (null)", () => Matches_WhenSearchIsEmpty_ShouldKeepEverything(null)),
            ("Matches_WhenNothingMatches_ShouldDropIt", Matches_WhenNothingMatches_ShouldDropIt));

        void Squares_WhenACardListsServices_ShouldGiveOneSquarePerVmWithItsPortsInOrder()
        {
            var web = Guest(1, "web-01", Service(443), Service(80));
            var app = Guest(2, "App-02", Service(8080));
            var card = new ServiceCategoryCard(ServiceCategory.Web,
            [
                Row(Use("dc", web, web.Services[0]), Use("dc", app, app.Services[0])),
                Row(Use("dc", web, web.Services[1]))
            ]);

            var squares = ServiceSquares.Squares(card);

            Assert.Multiple(() =>
            {
                Assert.That(squares.Select(s => s.Guest.Name), Is.EqualTo(new[] { "App-02", "web-01" }));
                Assert.That(squares[1].Uses.Select(u => u.Service.Port), Is.EqualTo(new[] { 80, 443 }));
            });
        }

        void Squares_WhenTheSameVmIdIsOnTwoDatacenters_ShouldKeepTwoSquares()
        {
            var lyon = Guest(100, "vm", Service(22));
            var paris = Guest(100, "vm", Service(22));
            var card = new ServiceCategoryCard(ServiceCategory.Remote, [Row(Use("lyon", lyon, lyon.Services[0]), Use("paris", paris, paris.Services[0]))]);

            Assert.That(ServiceSquares.Squares(card).Select(s => s.DatacenterId), Is.EquivalentTo(new[] { "lyon", "paris" }));
        }

        void Squares_WhenAServiceIsToReview_ShouldFlagItsSquare()
        {
            var cache = Guest(3, "cache-01", Service(6379) with { Review = true }, Service(22));
            var card = new ServiceCategoryCard(ServiceCategory.Data, [Row(cache.Services.Select(s => Use("dc", cache, s)).ToArray())]);

            Assert.That(ServiceSquares.Squares(card)[0].Review, Is.True);
        }

        void Matches_WhenSearchNamesTheVmOrTheService_ShouldKeepIt(string search)
        {
            var guest = Guest(4, "sql-04") with { Address = "10.0.0.4" };
            var service = Service(1433) with { Name = "SQL Server", Databases = ["ventes"], Container = "mssql" };

            Assert.That(ServiceSquares.Matches(guest, service, search), Is.True);
        }

        void Reach_WhenOneServiceIsExposed_ShouldBeInternet() =>
            Assert.That(ServiceSquares.Reach([Service(80) with { AllInterfaces = true }, Service(443) with { Exposed = true }]), Is.EqualTo(ServiceReach.Internet));

        void Reach_WhenListeningEverywhere_ShouldBeNetwork() =>
            Assert.That(ServiceSquares.Reach([Service(80), Service(443) with { AllInterfaces = true }]), Is.EqualTo(ServiceReach.Network));

        void Reach_WhenBoundToOneAddress_ShouldBeLocal() =>
            Assert.That(ServiceSquares.Reach([Service(80)]), Is.EqualTo(ServiceReach.Local));

        void Matches_WhenSearchIsEmpty_ShouldKeepEverything(string? search) =>
            Assert.That(ServiceSquares.Matches(Guest(1, "vm"), Service(80), search), Is.True);

        void Matches_WhenNothingMatches_ShouldDropIt() =>
            Assert.That(ServiceSquares.Matches(Guest(4, "sql-04") with { Address = "10.0.0.4" }, Service(1433) with { Name = "SQL Server" }, "redis"), Is.False);
    }

    private static GuestServiceDto Service(int port) => new() { Port = port, Name = "Service", Family = GuestServiceFamily.Other };

    private static GuestServicesDto Guest(int vmId, string name, params GuestServiceDto[] services) => new() { VmId = vmId, Name = name, Services = services };

    private static GuestServiceUse Use(string datacenterId, GuestServicesDto guest, GuestServiceDto service) => new(datacenterId, datacenterId, guest, service);

    private static ServiceCategoryRow Row(params GuestServiceUse[] uses) => new("Service", "", uses, false);
}
