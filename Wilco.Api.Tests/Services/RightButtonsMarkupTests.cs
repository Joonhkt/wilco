using System.Text.RegularExpressions;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     To the right of the power controls, Back up, Snapshot and Migrate stuck to one another, within the same discreet
///     outline, on a VM page as in the Inventory's bulk action bar.
/// </summary>
[TestFixture]
public sealed class RightButtonsMarkupTests
{
    private const string Right = ":is(.pw-backup, .pw-snapshot, .pw-migrate, .pw-split:has(> .pw-snapshot), .why-wrap:has(> :is(.pw-backup, .pw-snapshot, .pw-migrate, .pw-split:has(> .pw-snapshot))))";

    [Test]
    public void PowerButtons_ShouldRenderBackupThenSnapshotThenMigrate()
    {
        var markup = Read("Wilco.Web", "Shared", "Components", "Proxmox", "PowerButtons.razor");
        var backup = markup.IndexOf("pw-btn pw-backup", StringComparison.Ordinal);
        var snapshot = markup.IndexOf("pw-btn pw-snapshot ", StringComparison.Ordinal);
        var migrate = markup.IndexOf("pw-btn pw-migrate ", StringComparison.Ordinal);

        Assert.Multiple(() =>
        {
            Assert.That(backup, Is.GreaterThan(0));
            Assert.That(snapshot, Is.GreaterThan(backup));
            Assert.That(migrate, Is.GreaterThan(snapshot));
            Assert.That(markup, Does.Contain("pw-btn pw-backup @ActionTones.Css(ActionTone.Blue)"), "Sauvegarder : bleu clair");
            Assert.That(markup, Does.Contain("pw-btn pw-snapshot @ActionTones.Css(ActionTone.Neutral)"), "Snapshot : blanc légèrement gris, texte du thème");
            Assert.That(markup, Does.Contain("pw-btn pw-migrate @ActionTones.Css(ActionTone.Violet)"), "Migrer : violet clair, distinct du Snapshot");
            Assert.That(markup, Does.Contain("pw-btn pw-reboot pw-main act-yellow"), "Redémarrer : jaune sur fond clair, comme Réinitialiser");
        });
    }

    [Test]
    public void PowerButtons_RightButtons_ShouldShareTheOutlineAndOnlyTheFirstPushesRight()
    {
        var css = Read("Wilco.Web", "Shared", "Components", "Proxmox", "PowerButtons.razor.css").ReplaceLineEndings("\n");

        Assert.Multiple(() =>
        {
            Assert.That(css, Does.Contain(".pw-backup:not(.act-red),\n.pw-snapshot,\n.pw-migrate { border: 1px solid var(--border-color); }"),
                "Snapshot sans contour : il restait seul, en gris");
            Assert.That(css, Does.Not.Contain("background: var(--bg-card); color: var(--primary-text); }"), "le fond blanc effaçait la couleur de l'action");
            Assert.That(css, Does.Contain(".pw :is(.pw-backup:not(.act-red), .pw-snapshot, .pw-migrate):disabled"));
            Assert.That(css, Does.Contain($".pw ::deep > {Right} {{ margin-left: auto; }}"));
            Assert.That(css, Does.Contain($"~ {Right} {{ margin-left: 0; }}"), "Sauvegarder et Snapshot poussés loin de Migrer");
            Assert.That(css, Does.Not.Contain(".pw-backup + .pw-migrate"), "ancienne règle : Sauvegarder suivi de Migrer seulement");
        });
    }

    /// <summary>
    ///     VM page, buttons "too wide" and "stuck together instead of 2 groups of 3" → two role=group (power, then Back up,
    ///     Snapshot, Migrate), a larger gap between them, columns sized to their label.
    /// </summary>
    [Test]
    public void PowerButtons_Row_ShouldRenderTwoGroupsOfThreeWithAWiderGapBetween()
    {
        var markup = Read("Wilco.Web", "Shared", "Components", "Proxmox", "PowerButtons.razor").ReplaceLineEndings("\n");
        var css = Read("Wilco.Web", "Shared", "Components", "Proxmox", "PowerButtons.razor.css").ReplaceLineEndings("\n");
        var row = markup[markup.IndexOf("@if (Row)", StringComparison.Ordinal)..markup.IndexOf("@code {", StringComparison.Ordinal)];
        var power = markup[markup.IndexOf("void RenderPower(", StringComparison.Ordinal)..markup.IndexOf("void RenderSide(", StringComparison.Ordinal)];
        var side = markup[markup.IndexOf("void RenderSide(", StringComparison.Ordinal)..];
        string[] powerButtons = ["pw-btn pw-start", "pw-btn pw-stop pw-main", "pw-btn pw-reboot pw-main"];
        string[] sideButtons = ["pw-btn pw-backup", "pw-btn pw-snapshot pw-main", "pw-btn pw-migrate"];

        Assert.Multiple(() =>
        {
            Assert.That(Regex.Count(row, "<div class=\"pw-group [^\"]*\" role=\"group\""), Is.EqualTo(2), "deux groupes dans la rangée de la fiche VM");
            Assert.That(row, Does.Contain("pw-group-power\" role=\"group\" aria-label=\"@Label\">@{ RenderPower(__builder); }"));
            Assert.That(row, Does.Contain("pw-group-side\" role=\"group\" aria-label=\"@T(\"Sauvegarde et migration\")\">@{ RenderSide(__builder); }"));
            foreach (var button in powerButtons)
            {
                Assert.That(power, Does.Contain(button), "Démarrer, Éteindre, Redémarrer dans le 1er groupe");
            }

            foreach (var button in sideButtons)
            {
                Assert.That(side, Does.Contain(button), "Sauvegarder, Snapshot, Migrer dans le 2e groupe");
                Assert.That(power, Does.Not.Contain(button), "Sauvegarder, Snapshot, Migrer hors du 1er groupe");
            }
            Assert.That(Read("Wilco.Web", "Pages", "Vms", "VmDetail.razor"), Does.Contain("<PowerButtons Row=\"true\""));
            Assert.That(css, Does.Contain(".pw.pw-row { --pw-group-gap: 2rem; flex-wrap: nowrap; gap: 0.5rem var(--pw-group-gap);"), "écart entre les groupes : 2 rem, jamais sur deux lignes (n° 30)");
            Assert.That(css, Does.Contain(".pw-row .pw-group { display: inline-grid; grid-auto-flow: column; grid-auto-columns: 1fr; gap: 0.5rem;"),
                "trois colonnes égales à la largeur du plus long libellé du groupe, 0.5 rem dans un groupe");
            Assert.That(css, Does.Contain(".pw.pw-row.pw-icons").And.Contain(".pw.pw-row.pw-tight"), "place qui manque : resserré, puis icônes seules (pw-fit.js), jamais deux lignes");
            Assert.That(css, Does.Not.Contain("repeat(auto-fill, var(--pw-wide-w))"), "colonnes fixes de 8 rem : trop larges, un seul bloc");
        });
    }

    [Test]
    public void RowGestures_WhenAFunctionIsHeldOnOtherVmsOnly_ShouldGateEachGestureOnTheRowVm()
    {
        // Mixed roles (Operator on one VM, Read on another): a line action is decided on the VM of the line, not on
        // "the function held somewhere" (Start offered then refused on a read-only VM).
        var inventory = Read("Wilco.Web", "Pages", "Vms", "VmInventory.razor");
        var backups = Read("Wilco.Web", "Pages", "Reports", "BackupsReport.razor");

        Assert.Multiple(() =>
        {
            Assert.That(inventory, Does.Contain("CanOnRow(Capabilities.VmConsole, guest)").And.Contain("CanOnRow(Capabilities.VmPower, guest)")
                .And.Contain("CanOnRow(Capabilities.VmMigrate, guest)"));
            Assert.That(backups, Does.Contain("CanBackupVm(vm)"), "Rapports › Sauvegardes : « Sauvegarder maintenant » sur la VM de la ligne");
            // Docker (page, host, stack, menu of a line) and Vulnerabilities "Update", same rule.
            foreach (var file in new[] { "DockerRowMenu.razor", "DockerStackPage.razor.cs", "DockerHostPage.razor" })
                Assert.That(Read("Wilco.Web", "Pages", "Docker", file), Does.Not.Contain("_Access.Has(Capabilities.Vm"), file + " : geste réglé sur la VM hôte");
            Assert.That(Read("Wilco.Web", "Pages", "Docker", "DockerPage.razor"), Does.Contain("CanPowerOn(row.Host)").And.Contain("CanConsoleOn(row.Host)")
                .And.Contain("CanCommandOn(row.Host)").And.Contain("CanActOn(row.Host)"), "Docker : chaque ligne sur son hôte");
            var vulnerabilities = Read("Wilco.Web", "Pages", "Reports", "VulnerabilitiesReport.razor");
            Assert.That(vulnerabilities, Does.Contain("@if (CanUpdateRow(row) && hasUpdate)").And.Contain("@if (CanUpdateGuest(guest.Guest))").And.Not.Contain("CanUpdate && hasUpdate"),
                "Failles : « Mettre à jour » sur les VM de la ligne");
        });
    }

    [Test]
    public void InventoryBulkBar_ShouldPutBackupAndSnapshotInThePowerButtons_AndKeepTheOrderInTheMenu()
    {
        var markup = Read("Wilco.Web", "Pages", "Vms", "VmInventory.razor");
        var power = markup.IndexOf("<PowerButtons Label=", StringComparison.Ordinal);
        var end = markup.IndexOf("/>", power, StringComparison.Ordinal);
        var tag = markup[power..end];
        var menu = markup[markup.IndexOf("<Menu>", StringComparison.Ordinal)..markup.IndexOf("</Menu>", StringComparison.Ordinal)];
        int Item(string label) => menu.IndexOf($"@T(\"{label}\")", StringComparison.Ordinal);

        Assert.Multiple(() =>
        {
            Assert.That(tag, Does.Contain("OnBackup=").And.Contain("BackupExpanded=\"@(_Panel == BulkPanel.Backup)\"").And.Contain("OnSnapshot="));
            Assert.That(Regex.Count(markup, "<BulkButton Icon=\"bi-archive\""), Is.EqualTo(1), "Sauvegarder en gros bouton : seulement sans l'alimentation");
            Assert.That(Item("Sauvegarder"), Is.GreaterThan(0));
            Assert.That(Item("Snapshot"), Is.GreaterThan(Item("Sauvegarder")), "menu « ⋯ » : même ordre que la barre");
            Assert.That(menu.IndexOf("T(\"Migrer\")", StringComparison.Ordinal), Is.GreaterThan(Item("Snapshot")));
            Assert.That(menu[..Item("Snapshot")], Does.Contain("gbar-menu-item gbar-phone-only act-neutral\" disabled=\"@snapshotOff\""),
                "Snapshot est dans la barre sur ordinateur : dans « ⋯ » sur téléphone seulement");
        });
    }

    private static string Read(params string[] path) => ReadSource(Path.Combine([RepositoryRoot(), .. path]));
}
