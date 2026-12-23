namespace Wilco.Api.Tests.Services;

/// <summary>Small dialogs: layouts checked in the sources.</summary>
[TestFixture]
public sealed class PetitesFenetresMarkupTests
{
    [Test]
    public void NetworkIcons_ShouldBeRj45CableInCssAndNeverAPlug() =>
        Assert.Multiple(() =>
        {
            var css = Source("Wilco.Web", "wwwroot", "css", "proxmox.css");
            Assert.That(css, Does.Contain(".bi.wi-rj45-cable::before").And.Contain(".bi.wi-rj45-cable-off::before"));
            Assert.That(global::Entities.Services.CommandIcons.NicPlug, Is.EqualTo("wi-rj45-cable"));
            Assert.That(global::Entities.Services.CommandIcons.NicUnplug, Is.EqualTo("wi-rj45-cable-off"));
            foreach (var file in new[] { "GuestConfigCard.razor", "GuestNicLinkDialog.razor" })
                Assert.That(Source("Wilco.Web", "Pages", "Vms", file), Does.Not.Contain("bi-plug"), file);
            Assert.That(Source("Wilco.Web", "Pages", "Pbs", "PbsRestoreDialog.razor"), Does.Not.Contain("bi-plug"));
            Assert.That(css, Does.Match(@"\.bi\.wi-rj45-cable::before[^}]*mask: url"));
            Assert.That(css, Does.Match(@"\.bi\.wi-rj45-cable-off::before[^}]*mask: url"));
            Assert.That(css, Does.Contain(".nic-state-on { color: var(--success); }").And.Contain(".nic-state-off { color: var(--danger); }"));
            Assert.That(Source("Wilco.Web", "Pages", "Vms", "GuestConfigCard.razor"), Does.Contain("badge-danger config-link-down"));
        });

    private static string Source(params string[] parts) => ReadSource(Path.Combine([RepositoryRoot(), .. parts]));
}
