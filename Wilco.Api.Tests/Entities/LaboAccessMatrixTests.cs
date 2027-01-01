using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class LaboAccessMatrixTests
{
    private static LaboTemplateDto Template(int vmId, long id, bool cloudbase = true, bool present = true) =>
        new() { Id = id, VmId = vmId, Name = $"tpl-{vmId}", CloudbaseInit = cloudbase, Present = present, MemoryMb = 4096 };

    private static LaboTemplateAccessDto Line(long id, int vmId, LaboPrincipalType type, string principal = "", string label = "") =>
        new() { Id = id, TemplateVmId = vmId, PrincipalType = type, PrincipalId = principal, Label = label };

    private static LaboTemplateAccessPageDto Page() => new()
    {
        Configured = true,
        Templates = [Template(9006, 0, cloudbase: false), Template(9002, 2), Template(9001, 1), Template(9007, 7)],
        Lines =
        [
            Line(1, 9001, LaboPrincipalType.Group, "dev", "Équipe dev"), Line(2, 9001, LaboPrincipalType.User, "user:sophie", "Sophie L."),
            Line(3, 9002, LaboPrincipalType.Everyone, "", "Tout le monde")
        ],
        Groups = [new LaboPrincipalOption { Id = "dev", Label = "Équipe dev", Detail = "groupe local" }, new LaboPrincipalOption { Id = "n2", Label = "Support expert" }],
        People = [new LaboPrincipalOption { Id = "user:sophie", Label = "Sophie Laurent" }],
        Models = [new LaboModelDto { Id = 1, Name = "Combo", Vms = [new LaboModelVm { TemplateVmId = 9002 }, new LaboModelVm { TemplateVmId = 9001 }] }]
    };

    [Test]
    public void Build_ShouldPutEveryoneFirstThenGroupsThenPeopleWithALine()
    {
        var matrix = LaboAccessMatrix.Build(Page(), "Tout le monde");

        Assert.That(matrix.Columns.Select(c => (c.Type, c.Label)), Is.EqualTo(new[]
        {
            (LaboPrincipalType.Everyone, "Tout le monde"), (LaboPrincipalType.Group, "Équipe dev"), (LaboPrincipalType.User, "Sophie Laurent")
        }), "un groupe sans ligne (Support expert) n'a pas de colonne");
    }

    [Test]
    public void Build_WhenAGroupOrAPersonIsListedTwice_ShouldKeepTheFirst()
    {
        var page = Page();
        page = page with { Groups = [.. page.Groups, new LaboPrincipalOption { Id = "dev", Label = "Doublon" }], People = [.. page.People, .. page.People] };

        Assert.That(LaboAccessMatrix.Build(page, "Tout le monde").Columns.Select(c => c.Label), Is.EqualTo(new[] { "Tout le monde", "Équipe dev", "Sophie Laurent" }));
    }

    [Test]
    public void Build_ShouldListRetainedTemplatesFirstByVmId()
    {
        var matrix = LaboAccessMatrix.Build(Page(), "Tout le monde");

        Assert.That(matrix.Rows.Select(r => r.Template.VmId), Is.EqualTo(new[] { 9001, 9002, 9007, 9006 }));
    }

    [Test]
    public void Build_WhenTemplateIsOpenToEveryone_ShouldMarkOtherColumnsIncluded()
    {
        var row = LaboAccessMatrix.Build(Page(), "Tout le monde").Rows.Single(r => r.Template.VmId == 9002);

        Assert.That(row.Cells.Select(c => c.State),
            Is.EqualTo(new[] { LaboAccessCellState.Line, LaboAccessCellState.Included, LaboAccessCellState.Included }));
    }

    [Test]
    public void Build_ShouldCarryTheLineOfEachCell()
    {
        var row = LaboAccessMatrix.Build(Page(), "Tout le monde").Rows.Single(r => r.Template.VmId == 9001);

        Assert.Multiple(() =>
        {
            Assert.That(row.Cells.Select(c => c.State), Is.EqualTo(new[] { LaboAccessCellState.None, LaboAccessCellState.Line, LaboAccessCellState.Line }));
            Assert.That(row.Cells.Select(c => c.Line?.Id), Is.EqualTo(new long?[] { null, 1, 2 }));
            Assert.That(row.Models.Select(m => m.Name), Is.EqualTo(new[] { "Combo" }));
        });
    }

    [Test]
    public void Build_ShouldFlagTemplatesToReview()
    {
        var page = Page() with { Templates = [.. Page().Templates, Template(9008, 8, present: false)] };
        var matrix = LaboAccessMatrix.Build(page, "Tout le monde");

        Assert.Multiple(() =>
        {
            Assert.That(matrix.Rows.Single(r => r.Template.VmId == 9006).Review, Is.EqualTo(LaboTemplateReview.NoCloudbaseInit));
            Assert.That(matrix.Rows.Single(r => r.Template.VmId == 9007).Review, Is.EqualTo(LaboTemplateReview.NoLine), "retenu sans ligne");
            Assert.That(matrix.Rows.Single(r => r.Template.VmId == 9008).Review, Is.EqualTo(LaboTemplateReview.NoLine | LaboTemplateReview.Absent));
            Assert.That(matrix.Rows.Single(r => r.Template.VmId == 9001).Review, Is.EqualTo(LaboTemplateReview.None));
            Assert.That(matrix.ToReview, Is.EqualTo(3));
            Assert.That(matrix.Retained, Is.EqualTo(4));
        });
    }

    [Test]
    public void Build_WhenPrincipalIsUnknown_ShouldKeepTheLabelOfTheLine()
    {
        var page = Page() with { People = [] };

        var column = LaboAccessMatrix.Build(page, "Tout le monde").Columns.Single(c => c.Type == LaboPrincipalType.User);

        Assert.That(column.Label, Is.EqualTo("Sophie L."));
    }
}
