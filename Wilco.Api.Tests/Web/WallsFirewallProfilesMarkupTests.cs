using Wilco.Api.Tests.FakePve;

namespace Wilco.Api.Tests.Web;

/// <summary>Walls and firewall profiles: guards read in the markup.</summary>
[TestFixture]
public sealed class WallsFirewallProfilesMarkupTests
{
    private static string Read(params string[] path) => File.ReadAllText(Path.Combine([DemoCompose.Root, "Wilco.Web", .. path]));

    [Test]
    public void ShowAsync_WhenTheProfileEditorOpens_ShouldRenderBeforeShowingTheDialog()
    {
        // "Edit" on a profile applied nowhere opened an empty "New firewall profile": the window kept the previous render.
        var source = Read("Pages", "Tools", "FirewallProfileEditorDialog.razor");
        var show = source[source.IndexOf("public async Task ShowAsync(", StringComparison.Ordinal)..];
        var render = show.IndexOf("StateHasChanged();", StringComparison.Ordinal);

        Assert.That(render, Is.InRange(0, show.IndexOf("await _Dialog!.ShowAsync();", StringComparison.Ordinal)));
    }

    [Test]
    public void Load_WhenTheWallIsNewAndEmpty_ShouldNotSayTheTvKeepsAnOldGrid()
    {
        var source = Read("Pages", "Reports", "WallEditor.razor");

        Assert.That(source, Does.Contain("_Legacy = wall.Pages is null && wall.Blocks.Count > 0;"));
    }

    [Test]
    public void Markup_WhenARuleCarriesAProfileBadge_ShouldShowTheProfileNameNotItsKey()
    {
        var source = Read("Pages", "Vms", "GuestFirewallTab.razor");

        Assert.That(source, Does.Contain("</i> @ProfileName(profileKey)</span>"));
        Assert.That(source, Does.Not.Contain("</i> @profileKey</span>"));
        Assert.That(source, Does.Contain("_ProfileNames.GetValueOrDefault(key, key)"));
    }

    [Test]
    public void Markup_WhenTheProfileCardsShowButtons_ShouldUseTheSameStyleAsTheWallCards()
    {
        var profiles = Read("Pages", "Tools", "FirewallProfilesPage.razor");
        var footer = profiles[profiles.IndexOf("<footer class=\"fwl-card-actions\">", StringComparison.Ordinal)..];

        Assert.That(footer, Does.Contain("btn btn-sm btn-cmd act-blue\" @onclick=\"() => _Editor!.ShowAsync(current)\""));
        Assert.That(footer, Does.Contain("btn btn-sm btn-cmd\" data-tone=\"none\" @onclick=\"() => DuplicateAsync(current)\""));
        Assert.That(footer, Does.Contain("btn btn-sm btn-cmd act-red\" @onclick=\"() => DeleteAsync(current)\""));
        Assert.That(footer[..footer.IndexOf("</footer>", StringComparison.Ordinal)], Does.Not.Contain("btn-outline-secondary"));
    }

    [Test]
    public void Markup_WhenANewProfileOpens_ShouldJudgeTheInputOnlyAfterTheFirstSaveClick()
    {
        var source = Read("Pages", "Tools", "FirewallProfileEditorDialog.razor").ReplaceLineEndings("\n");

        Assert.That(source, Does.Contain("<FormError Message=\"@(_Touched ? Invalid : null)\"/>"));
        Assert.That(source, Does.Contain("disabled=\"@_Busy\" @onclick=\"SaveAsync\""));
        Assert.That(source, Does.Contain("Blocked=\"false\""));
        Assert.That(source, Does.Contain("_Touched = true;\n        if (Invalid is { } why)"));
        Assert.That(source, Does.Contain("_Touched = false;"));
    }

    [Test]
    public void ColumnEnd_WhenADragHoversAnEmptyColumn_ShouldSayDropHereLikeAFilledOne()
    {
        // "Drop here" only showed on a filled column; the empty column kept "Column N" even under the mouse.
        var source = Read("Pages", "Reports", "WallEditor.razor");
        var end = source[source.IndexOf("private RenderFragment ColumnEnd(", StringComparison.Ordinal)..];
        end = end[..end.IndexOf("// --- \"Add a block\" gallery", StringComparison.Ordinal)];

        Assert.That(end.IndexOf("@T(\"Déposer ici\")", StringComparison.Ordinal), Is.InRange(0, end.IndexOf("@T(\"Colonne {0}\"", StringComparison.Ordinal)),
            "sous la souris, « Déposer ici » passe avant le nom de la colonne vide");
    }

    [Test]
    public void ApplyDialogs_WhenTheApiRefuses_ShouldGreyTheButtonWithItsReasonUntilTheChoicesChange()
    {
        // "Apply profiles" and "Convert" stayed active after a refusal. A button that cannot be run is greyed out.
        var profiles = Read("Pages", "Tools", "FirewallProfileApplyDialog.razor");
        var convert = Read("Pages", "Vms", "GuestConvertDialog.razor");

        Assert.Multiple(() =>
        {
            Assert.That(profiles, Does.Contain("<DisabledReason Reason=\"@Refused\""));
            Assert.That(profiles, Does.Contain("Ready=\"@(AllArmed && Refused is null)\""));
            Assert.That(profiles, Does.Contain("_PreviewError = response.Success ? null : response.Error;"));
            Assert.That(profiles.Split("(_Preview, _PreviewError) = (null, null);").Length - 1, Is.EqualTo(3), "profil, réponse ou cible changés : le refus tombe");
            Assert.That(convert, Does.Contain("<DisabledReason Reason=\"@(Locked ? GuestLockRules.Tooltip : Refusal)\""));
            Assert.That(convert, Does.Contain("&& _Ready && Refusal is null"));
            Assert.That(convert, Does.Contain("ConversionRules.Refusal(Guest.Summary.Type"));
            Assert.That(convert, Does.Contain("_RefusedFor == (_Storage, _StopFirst)"));
        });
    }
}
