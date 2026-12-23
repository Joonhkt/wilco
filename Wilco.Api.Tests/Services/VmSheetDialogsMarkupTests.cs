using System.Text.RegularExpressions;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Page of a VM: a dialog opened by an entry of the "…" menu is rendered under the same function as that entry (otherwise the click does
///     nothing: "Clone" offered with "Create VMs", dialog rendered only with "Disks").
/// </summary>
[TestFixture]
public sealed class VmSheetDialogsMarkupTests
{
    [Test]
    public void VmSheetMarkup_WhenAButtonIsGrayedWithAReason_ShouldShowItInADisabledReasonBubble()
    {
        // A greyed-out .btn does not receive hover (pointer-events: none): its title is never shown. The reason (lock, Why) goes through
        // DisabledReason (Create a snapshot, Add a disk, HA, Apply the changes, firewall rules).
        var reason = new Regex("title=\"@(Why\\b|\\(Why\\b|\\(Locked \\?)", RegexOptions.CultureInvariant);
        var btn = new Regex("class=\"(?:[^\"]* )?btn(?: [^\"]*)?\"", RegexOptions.CultureInvariant);
        var offenders = new List<string>();
        foreach (var file in Directory.GetFiles(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Vms"), "*.razor"))
        {
            var text = File.ReadAllText(file);
            for (var start = text.IndexOf("<button", StringComparison.Ordinal); start >= 0; start = text.IndexOf("<button", start + 1, StringComparison.Ordinal))
            {
                var end = text.IndexOf("</button>", start, StringComparison.Ordinal);
                var element = end < 0 ? text[start..] : text[start..end];
                var before = text[..start].TrimEnd();
                var wrapped = before[(before.LastIndexOf('\n') + 1)..].Contains("<DisabledReason", StringComparison.Ordinal);
                if (!wrapped && btn.IsMatch(element) && element.Contains("disabled=\"", StringComparison.Ordinal) && reason.IsMatch(element))
                    offenders.Add($"{Path.GetFileName(file)} : {element.Split('\n')[0].Trim()}");
            }
        }

        Assert.That(offenders, Is.Empty);
    }
}
