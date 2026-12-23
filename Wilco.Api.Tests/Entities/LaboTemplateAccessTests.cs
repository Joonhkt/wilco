using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class LaboTemplateAccessTests
{
    private static readonly int[] _Retained = [9001, 9002, 9003, 9004];

    private static readonly LaboTemplateAccessDto[] _Lines =
    [
        new() { TemplateVmId = 9001, PrincipalType = LaboPrincipalType.Group, PrincipalId = "devs" },
        new() { TemplateVmId = 9002, PrincipalType = LaboPrincipalType.User, PrincipalId = "user:julie" },
        new() { TemplateVmId = 9003, PrincipalType = LaboPrincipalType.Everyone },
        // Line of a template that is no longer retained: ignored.
        new() { TemplateVmId = 9999, PrincipalType = LaboPrincipalType.Everyone }
    ];

    private static LaboViewer Viewer(string id, params string[] groups) => new(id, groups, IsAdmin: false);

    [Test]
    public void Visible_WhenMemberOfTheGroup_ShouldSeeTheGroupTemplate() =>
        Assert.That(LaboTemplateAccess.Visible(_Retained, _Lines, Viewer("user:karim", "devs")), Is.EquivalentTo(new[] { 9001, 9003 }));

    [Test]
    public void Visible_WhenNamedPersonally_ShouldSeeItsTemplate() =>
        Assert.That(LaboTemplateAccess.Visible(_Retained, _Lines, Viewer("user:julie")), Is.EquivalentTo(new[] { 9002, 9003 }));

    [Test]
    public void Visible_WhenNoLineTargetsThePerson_ShouldOnlySeeEveryoneTemplates() =>
        Assert.That(LaboTemplateAccess.Visible(_Retained, _Lines, Viewer("entra-oid", "support")), Is.EquivalentTo(new[] { 9003 }));

    [Test]
    public void Visible_WhenAdmin_ShouldSeeEveryRetainedTemplateEvenWithoutLine() =>
        Assert.That(LaboTemplateAccess.Visible(_Retained, _Lines, new LaboViewer("user:admin", [], IsAdmin: true)), Is.EquivalentTo(_Retained));

    [Test]
    public void Grants_WhenIdentifierDiffersOnlyByCase_ShouldNotMatch() =>
        Assert.That(LaboTemplateAccess.Grants(_Lines[1], Viewer("user:JULIE")), Is.False);

    [Test]
    public void ModelVisible_WhenOneTemplateIsHidden_ShouldNotOfferTheModel()
    {
        var visible = LaboTemplateAccess.Visible(_Retained, _Lines, Viewer("user:julie"));
        var combo = new LaboModelDto { Vms = [new LaboModelVm { TemplateVmId = 9002 }, new LaboModelVm { TemplateVmId = 9003 }] };
        var withAd = new LaboModelDto { Vms = [new LaboModelVm { TemplateVmId = 9002 }, new LaboModelVm { TemplateVmId = 9004 }] };

        Assert.Multiple(() =>
        {
            Assert.That(LaboTemplateAccess.ModelVisible(combo, visible), Is.True);
            Assert.That(LaboTemplateAccess.ModelVisible(withAd, visible), Is.False);
            Assert.That(LaboTemplateAccess.ModelVisible(new LaboModelDto(), visible), Is.False, "un modèle sans VM n'est jamais proposé");
        });
    }

    [Test]
    public void Of_ShouldTakeThePrincipalAndGroupsOfTheRights()
    {
        var viewer = LaboViewer.Of(new EffectiveAccessDto { PrincipalId = "user:karim", GroupIds = ["devs", "support"] }, isAdmin: false);

        Assert.Multiple(() =>
        {
            Assert.That(viewer.PrincipalId, Is.EqualTo("user:karim"));
            Assert.That(viewer.GroupIds, Is.EqualTo(new[] { "devs", "support" }));
            Assert.That(viewer.IsAdmin, Is.False);
        });
    }
}
