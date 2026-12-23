using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Column widths of the Tasks page: the longest English title fits entirely.</summary>
[TestFixture]
public sealed class TaskColumnsTests
{
    [Test]
    public void Duration_ShouldFitEnglishLabel()
    {
        // "DURATION" (spaced capitals) with the sort arrow needs more than 96 px: cut to "DURATION…" at 1920 px (U03 qualification).
        Assert.That(TaskColumns.Jobs.Single(c => c.Title == "Durée").Width, Is.GreaterThanOrEqualTo(112));
        Assert.That(TaskColumns.Proxmox(true).Single(c => c.Title == "Durée").Width, Is.GreaterThanOrEqualTo(112));
    }
}
