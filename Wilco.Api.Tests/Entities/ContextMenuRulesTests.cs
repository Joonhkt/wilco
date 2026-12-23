using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class ContextMenuRulesTests
{
    private const string Ui = "https://pve.example:8006";

    private static readonly Func<string, bool> _All = _ => true;
    private static readonly Func<string, bool> _None = _ => false;

    private static GuestSummary Guest(string status = "running", string? lockName = null, bool template = false) => new()
    {
        DatacenterId = "dc1", DatacenterName = "Paris", VmId = 101, Name = "web-01", Node = "pve1", Status = status, Lock = lockName,
        IsTemplate = template
    };

    private static ContextMenuItem Item(ContextMenu menu, string label) => menu.Items.Single(i => i.Label == label);

    private static IEnumerable<string> Labels(ContextMenu menu) => menu.Items.Where(i => i.Kind != ContextMenuKind.Separator).Select(i => i.Label);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Node_WhenAllRights_ShouldOfferMaintenanceThenLinks", Node_WhenAllRights_ShouldOfferMaintenanceThenLinks),
            ("Guest_WhenAllRightsAndRunning_ShouldOfferCommandsThenLinks", Guest_WhenAllRightsAndRunning_ShouldOfferCommandsThenLinks),
            ("Selection_WhenSeveralVmsAreChecked_ShouldActOnAllInTheirColors", Selection_WhenSeveralVmsAreChecked_ShouldActOnAllInTheirColors),
            ("Guest_WhenPowerItems_ShouldCarryTheirActionAndCommandIcon", Guest_WhenPowerItems_ShouldCarryTheirActionAndCommandIcon),
            ("Guest_WhenLocked_ShouldGreyWritesButKeepConsoleAndLinks", Guest_WhenLocked_ShouldGreyWritesButKeepConsoleAndLinks),
            ("Selection_WhenRightsAreMissingOrViewingAs_ShouldHideOrGrey", Selection_WhenRightsAreMissingOrViewingAs_ShouldHideOrGrey),
            ("Guest_WhenRunning_ShouldEnableOnlyShutdownAndReboot", Guest_WhenRunning_ShouldEnableOnlyShutdownAndReboot),
            ("Guest_WhenStopped_ShouldEnableStartAndHideConsole", Guest_WhenStopped_ShouldEnableStartAndHideConsole),
            ("Node_WhenViewingAs_ShouldGreyMaintenance", Node_WhenViewingAs_ShouldGreyMaintenance),
            ("Guest_WhenViewingAs_ShouldGreyEveryCommandButKeepLinks", Guest_WhenViewingAs_ShouldGreyEveryCommandButKeepLinks),
            ("Datacenter_WhenReadingIt_ShouldOfferOpenInventoryReportsAndProxmox", Datacenter_WhenReadingIt_ShouldOfferOpenInventoryReportsAndProxmox),
            ("Guest_WhenMigrateInPlace_ShouldOfferMigrateAsCommand", Guest_WhenMigrateInPlace_ShouldOfferMigrateAsCommand),
            ("Storage_WhenReadingTheDatacenter_ShouldOfferNodeStoragesAndProxmox", Storage_WhenReadingTheDatacenter_ShouldOfferNodeStoragesAndProxmox),
            ("Guest_WhenTemplate_ShouldHidePowerAndKeepMigration", Guest_WhenTemplate_ShouldHidePowerAndKeepMigration),
            ("Node_WhenReadingWithoutMaintenance_ShouldHaveNoCommand", Node_WhenReadingWithoutMaintenance_ShouldHaveNoCommand),
            ("Guest_WhenNoRight_ShouldOnlyOfferLinksWithoutSeparator", Guest_WhenNoRight_ShouldOnlyOfferLinksWithoutSeparator),
            ("Guest_WhenSuspendedLock_ShouldNotBeLocked", Guest_WhenSuspendedLock_ShouldNotBeLocked),
            ("Guest_WhenOnlyPowerRight_ShouldHideOtherCommands", Guest_WhenOnlyPowerRight_ShouldHideOtherCommands),
            ("GuestMenu_WhenPowerItemsAreListed_ShouldCarryTheirActionColor", GuestMenu_WhenPowerItemsAreListed_ShouldCarryTheirActionColor),
            ("""SelectionLabel_WhenOnlySomeCheckedVmsQualify_ShouldCountThem (PowerAction.Start, 3, 3, "Démarrer les 3")""", () => SelectionLabel_WhenOnlySomeCheckedVmsQualify_ShouldCountThem(PowerAction.Start, 3, 3, "Démarrer les 3")),
            ("""SelectionLabel_WhenOnlySomeCheckedVmsQualify_ShouldCountThem (PowerAction.Start, 3, 2, "Démarrer les 2 arrêtées")""", () => SelectionLabel_WhenOnlySomeCheckedVmsQualify_ShouldCountThem(PowerAction.Start, 3, 2, "Démarrer les 2 arrêtées")),
            ("""SelectionLabel_WhenOnlySomeCheckedVmsQualify_ShouldCountThem (PowerAction.Shutdown, 3, 1, "Éteindre la VM en marche")""", () => SelectionLabel_WhenOnlySomeCheckedVmsQualify_ShouldCountThem(PowerAction.Shutdown, 3, 1, "Éteindre la VM en marche")),
            ("""SelectionLabel_WhenOnlySomeCheckedVmsQualify_ShouldCountThem (PowerAction.Reboot, 3, 2, "Redémarrer les 2 en marche")""", () => SelectionLabel_WhenOnlySomeCheckedVmsQualify_ShouldCountThem(PowerAction.Reboot, 3, 2, "Redémarrer les 2 en marche")),
            ("Guest_WhenProxmoxUiUnknown_ShouldHideProxmoxLink", Guest_WhenProxmoxUiUnknown_ShouldHideProxmoxLink),
            ("Guest_WhenContainer_ShouldUseTheContainerIcon", Guest_WhenContainer_ShouldUseTheContainerIcon),
            ("Node_WhenOnlyAPoolIsVisible_ShouldOnlyOfferItsVms", Node_WhenOnlyAPoolIsVisible_ShouldOnlyOfferItsVms),
            ("Storage_WhenNoRightAndNoProxmox_ShouldBeEmpty", Storage_WhenNoRightAndNoProxmox_ShouldBeEmpty),
            ("Datacenter_WhenOnlyAPoolIsVisible_ShouldHideReports", Datacenter_WhenOnlyAPoolIsVisible_ShouldHideReports));

        void Node_WhenAllRights_ShouldOfferMaintenanceThenLinks()
        {
            var menu = ContextMenuRules.Node("dc1", "pve1", Ui, _All, viewingAs: false);

            Assert.Multiple(() =>
            {
                Assert.That(Labels(menu), Is.EqualTo(new[]
                {
                    Messages.Ui_Ctx_Maintenance, Messages.Ui_Ctx_NodeReboot, Messages.Ui_Ctx_NewVm, Messages.Ui_Ctx_NodeSheet, Messages.Ui_Ctx_NodeGuests,
                    Messages.Ui_Ctx_Updates, Messages.Ui_Ctx_Proxmox
                }));
                Assert.That(menu.Items[3].Kind, Is.EqualTo(ContextMenuKind.Separator));
                Assert.That(Item(menu, Messages.Ui_Ctx_NewVm).Href, Is.EqualTo("/inventory?dc=dc1&new=1&node=pve1"));
                Assert.That(Item(menu, Messages.Ui_Ctx_Maintenance).Href, Is.EqualTo(MaintenancePlanner.WizardPath("dc1", "pve1")));
                Assert.That(Item(menu, Messages.Ui_Ctx_NodeReboot).Href, Is.EqualTo(MaintenancePlanner.WizardPath("dc1", "pve1", MaintenancePlanner.PresetReboot)));
                Assert.That(Item(menu, Messages.Ui_Ctx_NodeReboot).Icon, Is.EqualTo(CommandIcons.Reboot));
                Assert.That(Item(menu, Messages.Ui_Ctx_NodeGuests).Href, Is.EqualTo(AppLinks.NodeInventory("dc1", "pve1")));
                Assert.That(Item(menu, Messages.Ui_Ctx_Updates).Href, Is.EqualTo(AppLinks.Node("dc1", "pve1", "updates")));
                Assert.That(Item(menu, Messages.Ui_Ctx_Proxmox).Href, Is.EqualTo(WebLinks.Node(Ui, "pve1")));
            });
        }

        void Guest_WhenAllRightsAndRunning_ShouldOfferCommandsThenLinks()
        {
            var menu = ContextMenuRules.Guest(Guest(), Ui, _All, viewingAs: false);

            Assert.Multiple(() =>
            {
                Assert.That(menu.Title, Is.EqualTo("web-01"));
                Assert.That(menu.Items.Select(i => i.Kind), Is.EqualTo(new[]
                {
                    ContextMenuKind.Power, ContextMenuKind.Power, ContextMenuKind.Power, ContextMenuKind.Console, ContextMenuKind.Link,
                    ContextMenuKind.Link, ContextMenuKind.Link, ContextMenuKind.Separator, ContextMenuKind.Link, ContextMenuKind.External
                }));
                Assert.That(Item(menu, Messages.Ui_Ctx_Migrate).Href, Is.EqualTo("/datacenters/dc1/vms/101?tab=migration"));
                Assert.That(Item(menu, Messages.Ui_Ctx_Backup).Href, Is.EqualTo("/datacenters/dc1/vms/101?tab=backups"));
                Assert.That(Item(menu, Messages.Ui_Ctx_MoveDisks).Href, Is.EqualTo("/datacenters/dc1/vms/101?tab=disks"));
                Assert.That(Item(menu, Messages.Ui_Ctx_GuestSheet).Href, Is.EqualTo("/datacenters/dc1/vms/101"));
                Assert.That(Item(menu, Messages.Ui_Ctx_Proxmox).Href, Is.EqualTo(WebLinks.Guest(Ui, GuestType.Qemu, 101)));
            });
        }

        void Selection_WhenSeveralVmsAreChecked_ShouldActOnAllInTheirColors()
        {
            var menu = ContextMenuRules.Selection("compta2", 3, canPower: true, a => a != PowerAction.Start, canMigrate: true, migrateBlocked: null,
                canBackup: true, backupBlocked: null, viewingAs: false);

            Assert.Multiple(() =>
            {
                Assert.That(menu.Title, Is.EqualTo("compta2 · 3 VM cochées"));
                Assert.That(Labels(menu), Is.EqualTo(new[] { "Démarrer les 3", "Éteindre les 3", "Redémarrer les 3", "Migrer", "Sauvegarder" }));
                Assert.That(Item(menu, "Démarrer les 3").Enabled, Is.False, "aucune VM cochée ne démarre");
                Assert.That(Item(menu, "Démarrer les 3").ToneCss, Is.EqualTo("act-green"));
                Assert.That(Item(menu, "Éteindre les 3").ToneCss, Is.EqualTo("act-red"));
                Assert.That(Item(menu, "Redémarrer les 3").ToneCss, Is.EqualTo("act-yellow"));
                Assert.That(Item(menu, "Migrer").Command, Is.EqualTo(ContextMenuRules.MigrateCommand));
            });
        }

        void Guest_WhenPowerItems_ShouldCarryTheirActionAndCommandIcon()
        {
            var menu = ContextMenuRules.Guest(Guest(), Ui, _All, viewingAs: false);

            Assert.Multiple(() =>
            {
                Assert.That(Item(menu, Messages.Ui_Ctx_Start).Power, Is.EqualTo(PowerAction.Start));
                Assert.That(Item(menu, Messages.Ui_Ctx_Start).Icon, Is.EqualTo(CommandIcons.Start));
                Assert.That(Item(menu, Messages.Ui_Ctx_Shutdown).Power, Is.EqualTo(PowerAction.Shutdown));
                Assert.That(Item(menu, Messages.Ui_Ctx_Reboot).Icon, Is.EqualTo(CommandIcons.Reboot));
                Assert.That(Item(menu, Messages.Ui_Ctx_Migrate).Icon, Is.EqualTo(CommandIcons.Migrate));
                Assert.That(Item(menu, Messages.Ui_Ctx_Backup).Icon, Is.EqualTo(CommandIcons.Backup));
                Assert.That(Item(menu, Messages.Ui_Ctx_Console).Icon, Is.EqualTo(CommandIcons.Console));
            });
        }

        void Guest_WhenLocked_ShouldGreyWritesButKeepConsoleAndLinks()
        {
            var menu = ContextMenuRules.Guest(Guest(lockName: "backup"), Ui, _All, viewingAs: false);

            Assert.Multiple(() =>
            {
                Assert.That(Item(menu, Messages.Ui_Ctx_Shutdown).Disabled, Is.EqualTo(GuestLockRules.Tooltip));
                Assert.That(Item(menu, Messages.Ui_Ctx_Migrate).Disabled, Is.EqualTo(GuestLockRules.Tooltip));
                Assert.That(Item(menu, Messages.Ui_Ctx_Backup).Enabled, Is.False);
                Assert.That(Item(menu, Messages.Ui_Ctx_MoveDisks).Enabled, Is.False);
                Assert.That(Item(menu, Messages.Ui_Ctx_Console).Enabled, Is.True);
                Assert.That(Item(menu, Messages.Ui_Ctx_GuestSheet).Enabled, Is.True);
            });
        }

        void Selection_WhenRightsAreMissingOrViewingAs_ShouldHideOrGrey()
        {
            var menu = ContextMenuRules.Selection("compta2", 2, canPower: false, _ => true, canMigrate: true, migrateBlocked: "Un seul datacenter",
                canBackup: false, backupBlocked: null, viewingAs: false);
            var viewing = ContextMenuRules.Selection("compta2", 2, canPower: true, _ => true, canMigrate: false, migrateBlocked: null,
                canBackup: false, backupBlocked: null, viewingAs: true);

            Assert.Multiple(() =>
            {
                Assert.That(Labels(menu), Is.EqualTo(new[] { "Migrer" }));
                Assert.That(Item(menu, "Migrer").Disabled, Is.EqualTo("Un seul datacenter"));
                Assert.That(viewing.Items.All(i => i.Disabled == Messages.Ui_Ctx_ViewingAs), Is.True);
            });
        }

        void Guest_WhenRunning_ShouldEnableOnlyShutdownAndReboot()
        {
            var menu = ContextMenuRules.Guest(Guest(), Ui, _All, viewingAs: false);

            Assert.Multiple(() =>
            {
                Assert.That(Item(menu, Messages.Ui_Ctx_Start).Enabled, Is.False);
                Assert.That(Item(menu, Messages.Ui_Ctx_Start).Disabled, Is.EqualTo(Messages.Ui_Ctx_NotNow));
                Assert.That(Item(menu, Messages.Ui_Ctx_Shutdown).Enabled, Is.True);
                Assert.That(Item(menu, Messages.Ui_Ctx_Reboot).Enabled, Is.True);
            });
        }

        void Guest_WhenStopped_ShouldEnableStartAndHideConsole()
        {
            var menu = ContextMenuRules.Guest(Guest("stopped"), Ui, _All, viewingAs: false);

            Assert.Multiple(() =>
            {
                Assert.That(Item(menu, Messages.Ui_Ctx_Start).Enabled, Is.True);
                Assert.That(Item(menu, Messages.Ui_Ctx_Shutdown).Enabled, Is.False);
                Assert.That(Item(menu, Messages.Ui_Ctx_Reboot).Enabled, Is.False);
                Assert.That(menu.Items.Any(i => i.Kind == ContextMenuKind.Console), Is.False);
            });
        }

        void Node_WhenViewingAs_ShouldGreyMaintenance()
        {
            var menu = ContextMenuRules.Node("dc1", "pve1", Ui, _All, viewingAs: true);

            Assert.Multiple(() =>
            {
                Assert.That(Item(menu, Messages.Ui_Ctx_Maintenance).Disabled, Is.EqualTo(Messages.Ui_Ctx_ViewingAs));
                Assert.That(Item(menu, Messages.Ui_Ctx_NodeReboot).Disabled, Is.EqualTo(Messages.Ui_Ctx_ViewingAs));
                Assert.That(Item(menu, Messages.Ui_Ctx_NewVm).Disabled, Is.EqualTo(Messages.Ui_Ctx_ViewingAs));
                Assert.That(Item(menu, Messages.Ui_Ctx_NodeSheet).Enabled, Is.True);
            });
        }

        void Guest_WhenViewingAs_ShouldGreyEveryCommandButKeepLinks()
        {
            var menu = ContextMenuRules.Guest(Guest(), Ui, _All, viewingAs: true);

            Assert.Multiple(() =>
            {
                Assert.That(menu.Items.Where(i => i.Kind is ContextMenuKind.Power or ContextMenuKind.Console || i.Href?.Contains("?tab=", StringComparison.Ordinal) == true)
                    .Select(i => i.Disabled), Is.All.EqualTo(Messages.Ui_Ctx_ViewingAs));
                Assert.That(Item(menu, Messages.Ui_Ctx_GuestSheet).Enabled, Is.True);
                Assert.That(Item(menu, Messages.Ui_Ctx_Proxmox).Enabled, Is.True);
            });
        }

        void Datacenter_WhenReadingIt_ShouldOfferOpenInventoryReportsAndProxmox()
        {
            var menu = ContextMenuRules.Datacenter("dc 1", "Paris", Ui, _All);

            Assert.Multiple(() =>
            {
                Assert.That(menu.Title, Is.EqualTo("Paris"));
                Assert.That(menu.Items.Where(i => i.Kind != ContextMenuKind.Separator).Select(i => i.Href),
                    Is.EqualTo(new[] { "/inventory?dc=dc%201&new=1", "/datacenters/dc%201", "/inventory?dc=dc%201", "/reports", WebLinks.Root(Ui) }));
                Assert.That(Item(menu, Messages.Ui_Ctx_Proxmox).Kind, Is.EqualTo(ContextMenuKind.External));
            });
        }

        void Guest_WhenMigrateInPlace_ShouldOfferMigrateAsCommand()
        {
            var item = Item(ContextMenuRules.Guest(Guest(), Ui, _All, viewingAs: false, migrateInPlace: true), Messages.Ui_Ctx_Migrate);

            Assert.Multiple(() =>
            {
                Assert.That(item.Kind, Is.EqualTo(ContextMenuKind.Command));
                Assert.That(item.Command, Is.EqualTo(ContextMenuRules.MigrateCommand));
                Assert.That(item.Href, Is.Null);
            });
        }

        void Storage_WhenReadingTheDatacenter_ShouldOfferNodeStoragesAndProxmox()
        {
            var menu = ContextMenuRules.Storage("dc1", "pve1", "local-zfs", Ui, _All);

            Assert.Multiple(() =>
            {
                Assert.That(menu.Title, Is.EqualTo("local-zfs"));
                Assert.That(Item(menu, Messages.Ui_Ctx_NodeStorages).Href, Is.EqualTo(AppLinks.Node("dc1", "pve1", "storage")));
                Assert.That(Item(menu, Messages.Ui_Ctx_Proxmox).Href, Is.EqualTo(WebLinks.Storage(Ui, "pve1", "local-zfs")));
                // "Prune" after "Edit", never first.
                var managed = ContextMenuRules.Storage("dc1", "pve1", "cephfs", Ui, _All, canManage: true, canPurge: true);
                Assert.That(managed.Items.Take(3).Select(i => i.Command),
                    Is.EqualTo(new[] { ContextMenuRules.StorageEditCommand, ContextMenuRules.StoragePurgeCommand, ContextMenuRules.StorageRemoveCommand }));
            });
        }

        void Guest_WhenTemplate_ShouldHidePowerAndKeepMigration()
        {
            var menu = ContextMenuRules.Guest(Guest("stopped", template: true), Ui, _All, viewingAs: false);

            Assert.Multiple(() =>
            {
                Assert.That(menu.Items.Any(i => i.Kind == ContextMenuKind.Power), Is.False, "masqués comme sur sa ligne");
                Assert.That(Item(menu, Messages.Ui_Ctx_Migrate).Disabled, Is.Null, "un modèle migre aussi, hors ligne");
            });
        }

        void Node_WhenReadingWithoutMaintenance_ShouldHaveNoCommand()
        {
            var menu = ContextMenuRules.Node("dc1", "pve1", Ui, c => c == Capabilities.Infrastructure, viewingAs: false);

            Assert.Multiple(() =>
            {
                Assert.That(Labels(menu), Does.Not.Contain(Messages.Ui_Ctx_Maintenance));
                Assert.That(menu.Items.Any(i => i.Kind == ContextMenuKind.Separator), Is.False);
            });
        }

        void Guest_WhenNoRight_ShouldOnlyOfferLinksWithoutSeparator()
        {
            var menu = ContextMenuRules.Guest(Guest(), Ui, _None, viewingAs: false);

            Assert.That(Labels(menu), Is.EqualTo(new[] { Messages.Ui_Ctx_GuestSheet, Messages.Ui_Ctx_Proxmox }));
            Assert.That(menu.Items.Any(i => i.Kind == ContextMenuKind.Separator), Is.False);
        }

        void Guest_WhenSuspendedLock_ShouldNotBeLocked()
        {
            var menu = ContextMenuRules.Guest(Guest("stopped", lockName: "suspended"), Ui, _All, viewingAs: false);

            Assert.That(Item(menu, Messages.Ui_Ctx_Start).Enabled, Is.True);
        }

        void Guest_WhenOnlyPowerRight_ShouldHideOtherCommands()
        {
            var menu = ContextMenuRules.Guest(Guest(), null, c => c == Capabilities.VmPower, viewingAs: false);

            Assert.That(Labels(menu), Is.EqualTo(new[] { Messages.Ui_Ctx_Start, Messages.Ui_Ctx_Shutdown, Messages.Ui_Ctx_Reboot, Messages.Ui_Ctx_GuestSheet }));
        }

        void GuestMenu_WhenPowerItemsAreListed_ShouldCarryTheirActionColor()
        {
            var menu = ContextMenuRules.Guest(Guest(), Ui, _All, viewingAs: false);

            Assert.That(menu.Items.Where(i => i.Power is not null).Select(i => i.ToneCss), Is.EqualTo(new[] { "act-green", "act-red", "act-yellow" }));
        }

        void SelectionLabel_WhenOnlySomeCheckedVmsQualify_ShouldCountThem(PowerAction action, int count, int allowed, string expected)
        {
            var verb = action switch { PowerAction.Start => "Démarrer", PowerAction.Shutdown => "Éteindre", _ => "Redémarrer" };

            Assert.That(ContextMenuRules.SelectionLabel(action, verb, count, allowed), Is.EqualTo(expected));
        }

        void Guest_WhenProxmoxUiUnknown_ShouldHideProxmoxLink() =>
            Assert.That(Labels(ContextMenuRules.Guest(Guest(), null, _All, viewingAs: false)), Does.Not.Contain(Messages.Ui_Ctx_Proxmox));

        void Guest_WhenContainer_ShouldUseTheContainerIcon() =>
            Assert.That(ContextMenuRules.Guest(Guest() with { Type = GuestType.Lxc }, Ui, _All, viewingAs: false).Icon, Is.EqualTo("bi-box"));

        void Node_WhenOnlyAPoolIsVisible_ShouldOnlyOfferItsVms() =>
            Assert.That(Labels(ContextMenuRules.Node("dc1", "pve1", null, _None, viewingAs: false)), Is.EqualTo(new[] { Messages.Ui_Ctx_NodeGuests }));

        void Storage_WhenNoRightAndNoProxmox_ShouldBeEmpty() =>
            Assert.That(ContextMenuRules.Storage("dc1", "pve1", "local", null, _None).Items, Is.Empty);

        void Datacenter_WhenOnlyAPoolIsVisible_ShouldHideReports() =>
            Assert.That(Labels(ContextMenuRules.Datacenter("dc1", "Paris", null, _None)), Is.EqualTo(new[] { Messages.Ui_Ctx_Open, Messages.Ui_Ctx_Inventory }));
    }
}
