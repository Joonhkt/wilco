extern alias WilcoWeb;

using Entities.Interfaces;
using Entities.Models;
using Entities.Services;
using ApiTokenRightsLabels = WilcoWeb::Wilco.Services.ApiTokenRightsLabels;
using JobFractionReader = WilcoWeb::Wilco.Services.JobFractionReader;

namespace Wilco.Api.Tests.Web;

/// <summary>
///     A single progress reader for all the maintenances of the banner no longer mixes the apt outputs of two
///     operations; a token right without ":" no longer brings down the tokens screen.
/// </summary>
[TestFixture]
public sealed class JobFractionReaderTests
{
    private static readonly string[] _Planned =
    [
        "The following packages will be upgraded:",
        "  libpve-common-perl pve-manager qemu-server proxmox-kernel-6.14",
        "4 upgraded, 0 newly installed, 0 to remove and 0 not upgraded."
    ];

    private static readonly string[] _Half =
    [
        .. _Planned,
        "Unpacking pve-manager (9.0.11) over (9.0.10) ...",
        "Unpacking qemu-server (9.0.23) over (9.0.22) ...",
        "Setting up pve-manager (9.0.11) ...",
        "Setting up qemu-server (9.0.23) ..."
    ];

    private static JobDto Job(string id) => new()
    {
        Id = id, Tool = "maintenance", Title = "t", DatacenterId = "dc-" + id, DatacenterName = id, RequestedBy = "jules",
        Steps = [new JobStepDto { Index = 2, Label = "Paquets", State = JobState.Running, HasOutput = true }]
    };

    [Test]
    public async Task FractionOf_WhenTwoMaintenancesShareAStepIndex_ShouldKeepEachOnesAptOutput()
    {
        var api = Substitute.For<IProxmoxApiClient>();
        api.GetJobStepOutputAsync("a", 2, Arg.Any<CancellationToken>()).Returns(ApiResponse<JobStepOutputDto>.Ok(new JobStepOutputDto { Lines = _Planned }));
        api.GetJobStepOutputAsync("b", 2, Arg.Any<CancellationToken>()).Returns(ApiResponse<JobStepOutputDto>.Ok(new JobStepOutputDto { Lines = _Half }));
        var reader = new JobFractionReader(api);
        var (a, b) = (Job("a"), Job("b"));

        await reader.ReadAsync(a);
        await reader.ReadAsync(b);

        Assert.Multiple(() =>
        {
            Assert.That(JobStepProgress.Apt(_Planned), Is.Not.EqualTo(JobStepProgress.Apt(_Half)), "deux avancements différents");
            Assert.That(reader.FractionOf(a, a.Steps[0]), Is.EqualTo(JobStepProgress.Apt(_Planned)));
            Assert.That(reader.FractionOf(b, b.Steps[0]), Is.EqualTo(JobStepProgress.Apt(_Half)));
        });
    }

    [Test]
    public void Target_WhenAGrantHasNoLevel_ShouldNameItInsteadOfThrowing()
    {
        Assert.Multiple(() =>
        {
            Assert.That(() => ApiTokenRightsLabels.Target("inventaire"), Throws.Nothing);
            Assert.That(ApiTokenRightsLabels.Target("inventaire"), Is.EqualTo(ApiTokenRightsLabels.Target("inventaire:r")));
        });
    }
}
