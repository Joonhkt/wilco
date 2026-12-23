using Entities.Localization;

namespace Wilco.Api.Tests.Entities;

/// <summary>French labels written outside the usual paths (tab title, ticket text, stack templates): each has its English key and goes through T.</summary>
[TestFixture]
public sealed class LocalizationTests
{
    private static string Source(params string[] path) => ReadSource(Path.Combine([RepositoryRoot(), .. path])).ReplaceLineEndings("\n");

    [Test]
    public void LibellesFrancaisConnusOntUneCleAnglaise()
    {
        string[] keys =
        [
            "Erreur", "Trace : {0}", "=== Erreur {0} ===", "Message : {0}", "Contexte : {0}", "TraceId : {0}", "--- Détails techniques ---",
            "n° {0}", "/etc entier", "Reprendre", "Uptime Kuma (sondes)", "Nginx (site statique)"
        ];

        var missing = keys.Where(k => !Text.English.TryGetValue(k, out var english) || string.IsNullOrWhiteSpace(english) || english == k).ToList();

        Assert.That(missing, Is.Empty, "clé anglaise absente dans Entities/Resources/Ui/en/*.json");
    }

    [Test]
    public void LibellesFrancaisConnusPassentParT()
    {
        var errorPage = Source("Wilco.Web", "Components", "ErrorPage.razor");
        var detail = Source("Wilco.Web", "Shared", "Components", "Dialog", "ErrorDetailModal.razor");
        var job = Source("Wilco.Web", "Pages", "Jobs", "JobPage.razor");
        var labo = Source("Wilco.Web", "Pages", "Labo", "LaboSettingsPage.razor");
        var restore = Source("Wilco.Web", "Pages", "Datacenters", "HostRestoreDialog.razor");
        var stack = Source("Wilco.Web", "Pages", "Vms", "NewStackForm.razor");

        Assert.Multiple(() =>
        {
            Assert.That(errorPage, Does.Contain("<title>@T(\"Erreur\") - @AppIdentity.Name</title>"));
            Assert.That(detail, Does.Contain("T(\"Trace : {0}\"").And.Contain("T(\"=== Erreur {0} ===\"").And.Contain("T(\"Message : {0}\"")
                .And.Contain("T(\"Contexte : {0}\"").And.Contain("T(\"TraceId : {0}\"").And.Contain("T(\"--- Détails techniques ---\")"));
            Assert.That(job, Does.Contain("T(\"Reprendre\"), Target:").And.Not.Contain(" \"Reprendre\", Target:"), "bouton de la confirmation de reprise");
            Assert.That(labo, Does.Not.Contain("$\"n° {"), "n° du groupe Guacamole");
            Assert.That(restore, Does.Contain("T(\"/etc entier\")"));
            Assert.That(stack, Does.Contain("T(t.Name)"), "nom du modèle de pile");
        });
    }

    [Test]
    public void DockerStackTemplates_WhenEnvHoldsAPlaceholder_ShouldBeNeutralEnglish()
    {
        var templates = Source("Entities", "Services", "DockerStackTemplates.cs");

        Assert.Multiple(() =>
        {
            Assert.That(templates, Does.Not.Contain("à-changer"));
            Assert.That(templates, Does.Contain("PASSWORD=change-me"));
        });
    }
}
