namespace Wilco.Api.Tests.Services;

/// <summary>
///     Read only: the API already refuses, the screen says so. "Migrate" depends on the right to act, missing right note on
///     opening the Tools dialogs, firewall addresses and datacenter options checked as you type.
/// </summary>
[TestFixture]
public sealed class ReadOnlyRightsMarkupTests
{
    [Test]
    public void VmDetail_Migrate_WhenReadOnly_ShouldBeGreyedWithItsReasonAmongTheOtherActions()
    {
        var markup = Read("Wilco.Web", "Pages", "Vms", "VmDetail.razor");
        var code = Read("Wilco.Web", "Pages", "Vms", "VmDetail.razor.cs");

        Assert.Multiple(() =>
        {
            Assert.That(markup, Does.Contain("MigrateDisabled=\"@(busyReason is not null || MigrateWhy is not null)\""), "barre : grisé sans la fonction d'agir");
            Assert.That(markup, Does.Not.Contain("else if (_CanSeeMigration)"), "plus de « Migrer » seul au milieu d'un vide");
            Assert.That(markup, Does.Contain("var migrateWhy = busyReason ?? MigrateWhy;"), "sans l'alimentation : dans « ⋯ », grisé avec la raison");
            Assert.That(code, Does.Contain("!_Guest.Allows(Capabilities.VmMigrate)"), "le droit de lire le plan ne suffit pas");
            Assert.That(code, Does.Contain("if (MigrateWhy is not null)\n            return;").Or.Contain("if (MigrateWhy is not null)\r\n            return;"));
        });
    }

    [TestCase("CpuBulkDialog.razor", "CpuBulkDialog.razor", "@Form")]
    [TestCase("RamReclaimDialog.razor", "RamReclaimPanel.razor", "@Analysis")] // the content is that of the panel, shared with the dedicated page
    public void ToolWindow_WhenRightIsMissing_ShouldSayItAtOpeningAndStayReadOnly(string file, string markupFile, string form)
    {
        var markup = Read("Wilco.Web", "Pages", "Tools", markupFile).ReplaceLineEndings("\n");
        var page = Read("Wilco.Web", "Pages", "Tools", "ToolsPage.razor");

        Assert.Multiple(() =>
        {
            Assert.That(page, Does.Contain($"<{file[..^6]} @ref=").And.Contain("MissingRight=\"WindowMissingRight\"/>"), "la page Outils donne le droit manquant");
            Assert.That(markup, Does.Contain("@if (RightMissing is { } missing)").And.Contain("bi-person-lock"), "note dite à l'ouverture");
            Assert.That(markup, Does.Contain($"<fieldset class=\"tool-readonly\" disabled=\"@ReadOnlyForm\">\n                {form}"), "formulaire en lecture seule");
            Assert.That(markup, Does.Contain("RightMissing is not null ? T(\"Lecture seule : droit manquant\")"), "bouton grisé avec la raison");
        });
    }

    [Test]
    public void NodeTuningPanel_WhenRightIsMissing_ShouldSayItAtOpening()
    {
        var markup = Read("Wilco.Web", "Pages", "Tools", "NodeTuningPanel.razor");

        Assert.That(markup, Does.Contain("@if (!CanAct && !_Access.IsViewingAs)").And.Contain("Il vous manque la fonction « {0} »"));
    }

    [Test]
    public void FirewallDialogs_ShouldCheckTheAddressesAsYouType()
    {
        var dc = Read("Wilco.Web", "Pages", "Datacenters", "DatacenterFirewallDialog.razor");
        var vm = Read("Wilco.Web", "Pages", "Vms", "GuestFirewallRuleDialog.razor");

        Assert.Multiple(() =>
        {
            Assert.That(dc, Does.Contain("@bind=\"_Rule.Source\" @bind:event=\"oninput\"").And.Contain("<FormError Message=\"@SourceError\"/>"));
            Assert.That(dc, Does.Contain("@bind=\"_Rule.Dest\" @bind:event=\"oninput\"").And.Contain("<FormError Message=\"@DestError\"/>"));
            Assert.That(dc, Does.Contain("Mode.Rule => SourceError is not null || DestError is not null"), "« Ajouter » grisé");
            Assert.That(vm, Does.Contain("@bind=\"_Source\" @bind:event=\"oninput\"").And.Contain("Blocked=\"@(SourceError is not null || PortError is not null)\""));
        });
    }

    [TestCase("ClusterOptionsDialog.razor", "@oninput=\"e => SetLimit(key, e.Value)\"")]
    [TestCase("BackupJobDialog.razor", "@oninput=\"e => SetKeep(key, e.Value)\"")]
    [TestCase("HaRuleDialog.razor", "@oninput=\"e => SetPriority(node, e.Value)\"")]
    [TestCase("DatacenterFirewallDialog.razor", "@bind=\"_MoveTo\" @bind:event=\"oninput\"")]
    public void DatacenterNumberFields_ShouldSayTheirMessageAsYouType(string file, string binding)
    {
        var markup = Read("Wilco.Web", "Pages", "Datacenters", file);

        Assert.That(markup, Does.Contain(binding), "message à la frappe, pas à la sortie du champ");
    }

    private static string Read(params string[] path) => ReadSource(Path.Combine([RepositoryRoot(), .. path]));
}
