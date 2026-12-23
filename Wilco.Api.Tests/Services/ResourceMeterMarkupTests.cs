using Entities.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Compact CPU / RAM indicator of the Inventory: what is checked in the sources.</summary>
[TestFixture]
public sealed class ResourceMeterMarkupTests
{
    [Test]
    public void ResourceMeter_ShouldDrawTheThreeShapesInOneComponent_AndTakeItsColorFromTheLevel()
    {
        var meter = Read("Wilco.Web", "Shared", "Components", "Proxmox", "ResourceMeter.razor");
        var css = Read("Wilco.Web", "Shared", "Components", "Proxmox", "ResourceMeter.razor.css");

        Assert.Multiple(() =>
        {
            // Thin bar (default), ring and half ring: three drawings, one component, one pure core.
            Assert.That(meter, Does.Contain("MeterShapes.Ring").And.Contain("MeterShapes.Half").And.Contain("meter-rail").And.Contain("ResourceMeterRules.Level("));
            Assert.That(meter, Does.Contain("viewBox=\"0 0 36 36\"").And.Contain("viewBox=\"0 0 44 26\"").And.Contain("stroke-dasharray=\"@fill 100\""));
            // Readable without the mouse: the detail is also the accessible name.
            Assert.That(meter, Does.Contain("role=\"img\"").And.Contain("aria-label=\"@Title\"").And.Contain("title=\"@Title\""));
            // Theme blue, orange and red from the tokens; stopped: nothing fills.
            Assert.That(css, Does.Contain("var(--thm-data, var(--primary))").And.Contain("--meter-c: var(--warning)").And.Contain("--meter-c: var(--danger)").And.Contain(".meter-off { --meter-c: transparent; }"));
        });
    }

    [Test]
    public void CssClass_WhenAShapeIsDrawn_ShouldBeOneTheStyleSheetKnows()
    {
        var css = Read("Wilco.Web", "Shared", "Components", "Proxmox", "ResourceMeter.razor.css");
        var meter = Read("Wilco.Web", "Shared", "Components", "Proxmox", "ResourceMeter.razor");

        Assert.Multiple(() =>
        {
            // Without a style sheet for "meter-anneau", the ring on the Inventory's phone view spread to 300 px.
            foreach (var shape in new[] { MeterShapes.Bar, MeterShapes.Ring, MeterShapes.Half })
                Assert.That(css, Does.Contain("." + MeterShapes.CssClass(shape)), shape);
            Assert.That(meter, Does.Not.Contain("meter-{shape}"));
        });
    }

    // A page whose code is in ".razor.cs" is read with it (markup then code).
    private static string Read(params string[] path)
    {
        var file = Path.Combine([RepositoryRoot(), .. path]);
        return ReadSource(file);
    }
}
