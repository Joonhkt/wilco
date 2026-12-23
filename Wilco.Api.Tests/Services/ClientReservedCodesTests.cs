using System.Reflection;
using System.Text.RegularExpressions;
using Entities.Validation;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Reserved codes of a client: each literal segment of the addresses of the Clients area (pages "/clients/…", routes "api/clients/…")
///     is one, otherwise a client with that code would have its page hidden by the page or the route ("/clients/alerts").
/// </summary>
[TestFixture]
public sealed partial class ClientReservedCodesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("ReservedCodes_ShouldCoverEveryLiteralRouteUnderApiClients", ReservedCodes_ShouldCoverEveryLiteralRouteUnderApiClients),
            ("ReservedCodes_ShouldCoverEveryPageOfTheClientsSpace", ReservedCodes_ShouldCoverEveryPageOfTheClientsSpace),
            ("ReservedAmong_WhenClientsAlreadyUseANewlyReservedCode_ShouldListThemSortedOnce", ReservedAmong_WhenClientsAlreadyUseANewlyReservedCode_ShouldListThemSortedOnce),
            ("""ReservedCodes_ShouldAllBeListedInTheRegistryHelp ("docs/clients-admin.md")""", () => ReservedCodes_ShouldAllBeListedInTheRegistryHelp("docs/clients-admin.md")),
            ("""ReservedCodes_ShouldAllBeListedInTheRegistryHelp ("docs/en/clients-admin.md")""", () => ReservedCodes_ShouldAllBeListedInTheRegistryHelp("docs/en/clients-admin.md")),
            ("Code_WhenCodeIsSondes_ShouldBeRejectedAsReserved", Code_WhenCodeIsSondes_ShouldBeRejectedAsReserved));

        void ReservedCodes_ShouldCoverEveryLiteralRouteUnderApiClients()
        {
            var literals = typeof(Program).Assembly.GetTypes()
                .Where(t => typeof(ControllerBase).IsAssignableFrom(t) && t.GetCustomAttribute<RouteAttribute>()?.Template == "api/clients")
                .SelectMany(t => t.GetMethods())
                .SelectMany(m => m.GetCustomAttributes<HttpMethodAttribute>())
                .Select(a => a.Template?.Split('/')[0])
                .Where(s => !string.IsNullOrEmpty(s) && !s.StartsWith('{'))
                .Distinct(StringComparer.Ordinal).ToList();

            Assert.That(literals, Is.Not.Empty, "routes littérales de api/clients trouvées");
            Assert.That(literals.Where(s => !ClientValidator.ReservedCodes.Contains(s!)), Is.Empty, "segments de route à réserver");
        }

        void ReservedCodes_ShouldCoverEveryPageOfTheClientsSpace()
        {
            var root = RepositoryRoot();
            var literals = Directory.GetFiles(Path.Combine(root, "Wilco.Web"), "*.razor", SearchOption.AllDirectories)
                .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                .SelectMany(f => PageRegex().Matches(File.ReadAllText(f)).Select(m => m.Groups["segment"].Value))
                .Distinct(StringComparer.Ordinal).ToList();

            Assert.That(literals, Is.Not.Empty, "pages de l'espace Clients trouvées");
            Assert.That(literals.Where(s => !ClientValidator.ReservedCodes.Contains(s)), Is.Empty, "segments de page à réserver");
        }

        void ReservedAmong_WhenClientsAlreadyUseANewlyReservedCode_ShouldListThemSortedOnce() =>
            // Upgrade check: "alertes" and "support" (newly reserved) are named, nothing is renamed automatically.
            Assert.Multiple(() =>
            {
                Assert.That(ClientValidator.ReservedAmong(["citadelle", "support", "alertes", "acme", "support"]), Is.EqualTo(new[] { "alertes", "support" }));
                Assert.That(ClientValidator.ReservedAmong(["citadelle", "Alertes", "acme"]), Is.Empty, "un code client est en minuscules");
            });

        void ReservedCodes_ShouldAllBeListedInTheRegistryHelp(string page)
        {
            var row = File.ReadAllLines(Path.Combine(RepositoryRoot(), page)).Single(l => l.StartsWith("| Code |", StringComparison.Ordinal));

            Assert.That(ClientValidator.ReservedCodes.Where(c => !row.Contains($"`{c}`", StringComparison.Ordinal)).Order(), Is.Empty,
                $"{page}, ligne « Code » du registre : chaque code réservé");
        }

        void Code_WhenCodeIsSondes_ShouldBeRejectedAsReserved() =>
            // /clients/sondes automatically redirects to /clients (ClientDetail): the page of a client "sondes" would be unreachable.
            Assert.That(ClientValidator.Code("sondes"), Does.StartWith("Le code « sondes » est réservé par l'application : choisissez"));
    }

    [GeneratedRegex("""@page "/clients/(?<segment>[a-z0-9_-]+)["/]""")]
    private static partial Regex PageRegex();
}
