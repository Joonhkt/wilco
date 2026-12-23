namespace Wilco.Api.Tests.Services;

/// <summary>"My tasks" tray: when the counter counts more lines than the unfolded list shows, a "+ N more" line leads to the actions
/// page.</summary>
[TestFixture]
public sealed class TaskTrayMoreMarkupTests
{
    [Test]
    public void ExpandedList_WhenMoreEntriesThanTheLimit_ShouldShowAMoreLineLinkingToTheFullList()
    {
        var razor = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Shared", "Components", "Proxmox", "TaskTray.razor"));
        var list = razor[razor.IndexOf("_Entries.Take(_MaxEntries)", StringComparison.Ordinal)..];

        Assert.Multiple(() =>
        {
            Assert.That(list, Does.Contain("_Entries.Count > _MaxEntries"));
            Assert.That(list, Does.Contain("Words.Format(_Entries.Count - _MaxEntries, T(\"+ {0} autre\"), T(\"+ {0} autres\"))"), "singulier « + 1 autre », pluriel au-delà");
            Assert.That(list[..list.IndexOf("</ul>", StringComparison.Ordinal)], Does.Contain("AppLinks.MyActions"));
        });
    }
}
