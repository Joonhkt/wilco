extern alias WilcoWeb;
using Entities.Models;
using ClientCheckTexts = WilcoWeb::Wilco.Pages.Clients.ClientCheckTexts;

namespace Wilco.Api.Tests.Entities;

/// <summary>Version in the header of the Semaphore Configuration block: "v1.3.0 up to date", never a "v" stuck to a word.</summary>
[TestFixture]
public sealed class ClientVersionTagTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("VersionTag_WhenUpToDate_ShouldPutTheVBeforeTheNumber", VersionTag_WhenUpToDate_ShouldPutTheVBeforeTheNumber),
            ("VersionTag_WhenUpdateAvailable_ShouldNameBothVersions", VersionTag_WhenUpdateAvailable_ShouldNameBothVersions),
            ("VersionTag_WhenLatestUnknown_ShouldKeepTheVersionAlone", VersionTag_WhenLatestUnknown_ShouldKeepTheVersionAlone),
            ("VersionTag_WhenInstalledMissing_ShouldSayUnknownWithoutAStrayV (null)", () => VersionTag_WhenInstalledMissing_ShouldSayUnknownWithoutAStrayV(null)),
            ("""VersionTag_WhenInstalledMissing_ShouldSayUnknownWithoutAStrayV ("")""", () => VersionTag_WhenInstalledMissing_ShouldSayUnknownWithoutAStrayV("")),
            ("""VersionTag_WhenInstalledMissing_ShouldSayUnknownWithoutAStrayV ("  ")""", () => VersionTag_WhenInstalledMissing_ShouldSayUnknownWithoutAStrayV("  ")));

        void VersionTag_WhenUpToDate_ShouldPutTheVBeforeTheNumber()
        {
            var version = new ClientVersionDto { Level = ClientCheckLevel.Ok, Installed = "1.3.0" };

            Assert.That(ClientCheckTexts.VersionTag(version), Is.EqualTo("v1.3.0 à jour"));
        }

        void VersionTag_WhenUpdateAvailable_ShouldNameBothVersions()
        {
            var version = new ClientVersionDto { Level = ClientCheckLevel.Warning, Installed = "1.3.0", Latest = "1.4.0", UpdateAvailable = true };

            Assert.That(ClientCheckTexts.VersionTag(version), Is.EqualTo("v1.3.0 · v1.4.0 disponible"));
        }

        void VersionTag_WhenLatestUnknown_ShouldKeepTheVersionAlone()
        {
            var version = new ClientVersionDto { Level = ClientCheckLevel.Unknown, Installed = "1.3.0" };

            Assert.That(ClientCheckTexts.VersionTag(version), Is.EqualTo("v1.3.0 (dernière version inconnue)"));
        }

        void VersionTag_WhenInstalledMissing_ShouldSayUnknownWithoutAStrayV(string? installed)
        {
            var version = new ClientVersionDto { Level = ClientCheckLevel.Ok, Installed = installed };

            Assert.That(ClientCheckTexts.VersionTag(version), Is.EqualTo("version inconnue"));
        }
    }
}
