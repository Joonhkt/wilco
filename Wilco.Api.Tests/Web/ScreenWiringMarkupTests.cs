using Entities.Validation;

namespace Wilco.Api.Tests.Web;

/// <summary>Guard of the screen wiring (reading the sources).</summary>
[TestFixture]
public sealed class ScreenWiringMarkupTests
{
    private static string Web(string file) => RepositoryFiles.ReadSource(Path.Combine(RepositoryFiles.RepositoryRoot(), "Wilco.Web", "Pages", file));

    [Test]
    public void StorageAdd_WhenTheNameIsAlreadyTaken_ShouldBeCheckedWhileTypingAgainstTheClusterStorages()
    {
        Assert.Multiple(() =>
        {
            Assert.That(Web("Datacenters/StorageAddDialog.razor"), Does.Contain("StorageAddRules.Validate(Request, ExistingIds,"));
            Assert.That(Web("Datacenters/DatacenterStoragesTab.razor"), Does.Contain("ExistingIds=\"@([.. Rows.Select(r => r.Storage)])\""));
        });
    }

    [Test]
    public void CephPools_WhenListed_ShouldShowOneUsedFigureTheNetOneWithTheRawOnHover()
    {
        var page = Web("Ceph/CephPage.razor");
        Assert.Multiple(() =>
        {
            Assert.That(page, Does.Not.Contain("Utilisé (brut)"));
            Assert.That(page, Does.Contain("DisplayFormat.Bytes(CephPoolRules.NetUsed(pool))"));
            Assert.That(page, Does.Not.Contain("@DisplayFormat.Bytes(pool.BytesUsed)"));
            // The difference with the Storage tab (data before compression) is said on hover.
            Assert.That(page, Does.Contain("avant compression"));
        });
    }

    // /account#notifications scrolls to the grid after loading.
    [Test]
    public void AccountPage_WhenOpenedWithAFragment_ShouldScrollToItAfterLoading()
    {
        var page = Web("Account/AccountPage.razor");
        Assert.Multiple(() =>
        {
            Assert.That(page, Does.Contain("_PendingFragment = new Uri(_Navigation.Uri).Fragment"));
            Assert.That(page, Does.Contain("await ScrollToAsync(id);"));
        });
    }

    // The hint for a storage name says "_", which the rule (RegexPatterns.StorageId) accepts.
    [Test]
    public void StorageAddDialog_WhenNamingAStorage_ShouldHintTheUnderscoreTheRuleAllows()
    {
        Assert.Multiple(() =>
        {
            Assert.That(Web("Datacenters/StorageAddDialog.razor"), Does.Contain("point, soulignement et tiret"));
            Assert.That(ProxmoxValidator.StorageId("nfs_nas.1"), Is.Null);
        });
    }

    // A list that has been read and holds choices does not say "Nothing found".
    [Test]
    public void StorageAddDialog_WhenAListHoldsChoices_ShouldNotSayNothingFound()
    {
        var dialog = Web("Datacenters/StorageAddDialog.razor");
        Assert.Multiple(() =>
        {
            Assert.That(dialog, Does.Not.Contain("T(\"Lecture de Ceph\") : T(\"Rien trouvé dans Ceph\")"));
            Assert.That(dialog, Does.Not.Contain("T(\"Lecture du nœud\") : T(\"Rien trouvé sur ce nœud\")"));
            Assert.That(dialog, Does.Not.Contain("Placeholder=\"@T(\"Lister d'abord"));
        });
    }

    // A job of 6 VMs folds a single line, "+ 1 autre" and not "+ 1 autres".
    [Test]
    public void BackupJobRow_WhenOneVmIsFolded_ShouldSayOneOther()
    {
        var row = RepositoryFiles.ReadSource(Path.Combine(RepositoryFiles.RepositoryRoot(), "Wilco.Web", "Shared", "Components", "Proxmox", "BackupJobRow.razor"));
        Assert.Multiple(() =>
        {
            Assert.That(row, Does.Contain("T(\"+ 1 autre\")"));
            Assert.That(row, Does.Not.Contain("@T(\"+ {0} autres\", lines.Count - Folded)"));
        });
    }

    // "+ 1 autres" (same family as the previous case): only one left → singular.
    [Test]
    public void FoldedLists_WhenOnlyOneIsLeft_ShouldSayOneOther()
    {
        Assert.Multiple(() =>
        {
            Assert.That(Web("Datacenters/StorageRemoveDialog.razor"), Does.Contain("removal.Uses.Count - 10 == 1"));
            Assert.That(Web("Datacenters/DatacenterIdentities.razor"), Does.Contain("data.Accounts.Count - IdentityBlockRules.Visible == 1"));
        });
    }

    // Retention of a PBS job ("garder 1 jour", never "1 jours").
    [Test]
    public void PbsJobsTab_WhenARetentionIsOne_ShouldUseTheSingular()
    {
        var tab = Web("Pbs/PbsJobsTab.razor");
        Assert.Multiple(() =>
        {
            Assert.That(tab, Does.Contain("T(\"1 jour\"), T(\"{0} jours\")"));
            Assert.That(tab, Does.Contain("days == 1 ? T(\"{0} · ne revérifie pas avant 1 jour\", store)"));
        });
    }

    // The window of a job carries the name of its row (BackupPlannerRules.Name), not its comment, which changes as you type.
    [Test]
    public void BackupJobDialog_WhenEditing_ShouldTitleItWithTheNameOfTheRow()
    {
        var dialog = Web("Datacenters/BackupJobDialog.razor");
        Assert.Multiple(() =>
        {
            Assert.That(dialog, Does.Contain("BackupPlannerRules.Name(editing)"));
            Assert.That(dialog, Does.Not.Contain("private string DisplayName => _Comment"));
        });
    }

    [Test]
    public void BackupsTab_WhenOpened_ShouldShowTheKnownListAtOnceThenReread()
    {
        Assert.Multiple(() =>
        {
            Assert.That(Web("Vms/GuestBackupsTab.razor"), Does.Contain("_Data ??= Known;"));
            Assert.That(Web("Vms/VmDetail.razor"), Does.Contain("Known=\"_BackupsKnown\""));
            Assert.That(Web("Vms/VmDetail.razor"), Does.Contain("OnBackupsChanged(backups.Success ? backups.Data : null);"));
            // The list re-read by the tab (deletion) updates the "Backup …" status dot.
            Assert.That(Web("Vms/GuestBackupsTab.razor"), Does.Contain("await OnBackupsChanged.InvokeAsync(_Data);"));
            Assert.That(Web("Vms/VmDetail.razor"), Does.Contain("OnBackupsChanged=\"OnBackupsChanged\""));
        });
    }

    [Test]
    public void PbsDeleteDialog_WhenAGroupIsProtected_ShouldOfferUnprotectInTheSameWindow()
    {
        var dialog = Web("Pbs/PbsGroupsDialog.razor");
        Assert.Multiple(() =>
        {
            Assert.That(dialog, Does.Contain("PbsOperationRules.ProtectedGroups(Skipped.Select(s => s.Group))"));
            Assert.That(dialog, Does.Contain("ShowAsync(PbsGroupAction.Unprotect, protectedGroups)"));
        });
    }
}
