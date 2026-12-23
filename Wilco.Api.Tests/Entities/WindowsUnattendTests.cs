using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Unattended installation of Windows: folder of the VirtIO drivers.</summary>
[TestFixture]
public sealed class WindowsUnattendTests
{
    [TestCase("local:iso/fr-fr_windows_server_2025_x64_dvd.iso", "2k25")]
    [TestCase("local:iso/fr-fr_windows_server_2022_x64_dvd.iso", "2k22")]
    [TestCase("local:iso/en-us_windows_server_2019_x64_dvd.iso", "2k19")]
    [TestCase("local:iso/en-us_windows_server_2016_x64_dvd.iso", "2k16")]
    [TestCase("nas2019:iso/fr-fr_windows_server_2022_x64_dvd.iso", "2k22", TestName = "DriverFolder_ShouldFollowIso_NotTheStorageName")]
    [TestCase("local:iso/26100.1742.240906-0331.ge_release_SERVER_EVAL_x64FRE_fr-fr.iso", "2k25")]
    [TestCase("local:iso/20348.169.210806-2348.fe_release_svc_refresh_SERVER_EVAL_x64FRE_en-us.iso", "2k22")]
    [TestCase("local:iso/17763.737.190906-2324.rs5_release_svc_refresh_SERVER_EVAL_x64FRE_en-us_1.iso", "2k19")]
    [TestCase("local:iso/14393.0.161119-1705.RS1_REFRESH_SERVER_EVAL_X64FRE_EN-US.ISO", "2k16")]
    [TestCase("local:iso/Win11_24H2_French_x64.iso", "w11")]
    [TestCase("local:iso/en-us_windows_10_enterprise_ltsc_2019_x64_dvd.iso", "w10")]
    [TestCase("local:iso/win.iso", "2k22")]
    public void DriverFolder_ShouldFollowIso(string iso, string expected) => Assert.That(WindowsUnattend.DriverFolder(iso), Is.EqualTo(expected));
}
