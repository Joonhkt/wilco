namespace Wilco.Api.Tests.Services;

/// <summary>Infra and Docker: layouts checked in the sources.</summary>
[TestFixture]
public sealed class InfraAndDockerLayoutMarkupTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("DatacenterHosts_WhenSeveralAlerts_ShouldTranslateTheCount", DatacenterHosts_WhenSeveralAlerts_ShouldTranslateTheCount),
            ("DockerCliEquivalent_WhenOpened_ShouldSayTheCommandsRunOnTheDockerHostVm", DockerCliEquivalent_WhenOpened_ShouldSayTheCommandsRunOnTheDockerHostVm));

        void DatacenterHosts_WhenSeveralAlerts_ShouldTranslateTheCount() =>
            Assert.Multiple(() =>
            {
                var markup = Source("Wilco.Web", "Pages", "Datacenters", "DatacenterHosts.razor");
                Assert.That(markup, Does.Contain("T(\"{0} alertes\", alerts.Count)"));
                Assert.That(markup, Does.Not.Contain("$\"{alerts.Count} alertes\""));
                Assert.That(global::Entities.Localization.Text.English.GetValueOrDefault("{0} alertes"), Is.EqualTo("{0} alerts"));
            });

        void DockerCliEquivalent_WhenOpened_ShouldSayTheCommandsRunOnTheDockerHostVm() =>
            Assert.Multiple(() =>
            {
                Assert.That(Source("Wilco.Web", "Pages", "Docker", "DockerPage.razor"), Does.Contain("CliIntro=\"@T(\"Ce que cette vue fait sous le capot, reproductible dans un shell sur la VM hôte Docker"));
                Assert.That(Source("Wilco.Web", "Shared", "Components", "Proxmox", "PageMoreMenu.razor"), Does.Contain("Intro=\"@CliIntro\""));
            });
    }

    private static string Source(params string[] parts) => ReadSource(Path.Combine([RepositoryRoot(), .. parts]));
}
