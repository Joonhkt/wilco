namespace Wilco.Api.Tests.Services;

/// <summary>
///     Action planner: action dialogs in scheduling mode only show what the step keeps (the rest is
///     lost at "Confirm the action"), the calendar block only opens scheduling with the right to plan, the calendar's "greyed
///     background" toggle recomputes the list. Checked in the sources (no bUnit).
/// </summary>
[TestFixture]
public sealed class PlannerScheduleFieldsMarkupTests
{
    private static string Source(params string[] parts) => ReadSource(Path.Combine([RepositoryRoot(), "Wilco.Web", .. parts]));

    /// <summary>False if the closest <c>@if (</c> before the anchor (anchor line included) does not contain "!ScheduleMode".</summary>
    private static bool HiddenInScheduleMode(string markup, string anchor)
    {
        var at = markup.IndexOf(anchor, StringComparison.Ordinal);
        Assert.That(at, Is.GreaterThanOrEqualTo(0), anchor);
        var lineEnd = markup.IndexOf('\n', at);
        var before = markup[..(lineEnd < 0 ? markup.Length : lineEnd)];
        var open = before.LastIndexOf("@if (", StringComparison.Ordinal);
        if (open < 0)
            return false;
        var condition = before[open..(before.IndexOf('\n', open) is var nl and >= 0 ? nl : before.Length)];
        return condition.Contains("!ScheduleMode", StringComparison.Ordinal);
    }

    [Test]
    public void ScheduleMode_hides_description()
    {
        var markup = Source("Pages", "Vms", "BulkSnapshotDialog.razor");
        Assert.Multiple(() =>
        {
            Assert.That(HiddenInScheduleMode(markup, "for=\"bsn-desc\""), Is.True, "libellé de la description");
            Assert.That(HiddenInScheduleMode(markup, "id=\"bsn-desc\""), Is.True, "champ de la description");
        });
    }

    [TestCase("for=\"bk-compress\"")]
    [TestCase("id=\"bk-notes\"")]
    [TestCase("@T(\"Protégée\")")]
    public void PlanificationMasqueLesChampsSansEffet(string anchor) =>
        Assert.That(HiddenInScheduleMode(Source("Pages", "Vms", "GuestBackupDialog.razor"), anchor), Is.True, anchor);

    [TestCase("aria-label=\"@T(\"Disques à déplacer\")\"")]
    [TestCase("<div class=\"vmx-note\" role=\"note\">")]
    [TestCase("aria-label=\"@T(\"Choix du stockage\")\"")]
    [TestCase("La VM a des snapshots : Proxmox")]
    [TestCase("@T(\"Supprimer les anciens volumes après la copie\")")]
    [TestCase("class=\"vmx-refusal\"")]
    public void PlanificationNeMontrePasLesCasesSansEffet(string anchor) =>
        Assert.That(HiddenInScheduleMode(Source("Pages", "Vms", "GuestDisksMoveDialog.razor"), anchor), Is.True, anchor);

    [Test]
    public void Agenda_block_has_no_link_without_plan_right()
    {
        var page = Source("Pages", "Tools", "ActionPlannerPage.razor");
        var start = page.IndexOf("private PlanningAgendaItem ToItem(", StringComparison.Ordinal);
        var body = page[start..page.IndexOf("private static string ToneOf(", start, StringComparison.Ordinal)];
        Assert.That(body, Does.Contain("_Access.CanPlan(item.DatacenterId)"), "le lien du bloc suit la règle de la liste");
    }

    [Test]
    public void BackgroundToggle_ShouldRecomputeVisible()
    {
        var agenda = Source("Shared", "Components", "Planning", "PlanningAgenda.razor");
        var toggle = agenda.IndexOf("@onclick=\"() => { _ShowBackground", StringComparison.Ordinal);
        Assert.That(toggle, Is.GreaterThanOrEqualTo(0), "la bascule ne change pas seulement le drapeau");
        Assert.That(agenda[toggle..agenda.IndexOf("</button>", toggle, StringComparison.Ordinal)], Does.Contain("Recompute()"));
    }
}
