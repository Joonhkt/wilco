using System.Globalization;
using Entities.Localization;
using Entities.Models;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Navigation: ratchets on the markup and the texts it touches.</summary>
[TestFixture]
public sealed class NavigationMarkupTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("ClientParameterForm_WhenShownInEnglish_ShouldTranslateTheKnownSurveyTexts", ClientParameterForm_WhenShownInEnglish_ShouldTranslateTheKnownSurveyTexts),
            ("JobWarnings_WhenTheJobEndedWithWarnings_ShouldGiveEachReasonOnce", JobWarnings_WhenTheJobEndedWithWarnings_ShouldGiveEachReasonOnce),
            ("AccessChanges_WhenComparingTwoReads_ShouldSeeOnlyRealChanges", AccessChanges_WhenComparingTwoReads_ShouldSeeOnlyRealChanges),
            ("AccessResolverInvalidate_WhenRightsChange_ShouldTellTheOpenPages", AccessResolverInvalidate_WhenRightsChange_ShouldTellTheOpenPages));

        // <summary>
        // Resuming a deployment in English: labels, help texts and choices written in Semaphore go through T, translated if they are
        // known (demo questionnaire), as is otherwise.
        // </summary>
        void ClientParameterForm_WhenShownInEnglish_ShouldTranslateTheKnownSurveyTexts()
        {
            var form = Read("Wilco.Web", "Pages", "Clients", "ClientParameterForm.razor");
            string size, medium, unknown;
            var culture = CultureInfo.CurrentUICulture;
            try
            {
                CultureInfo.CurrentUICulture = Languages.EnglishCulture;
                size = Text.T("Taille");
                medium = Text.T("Moyenne (6 vCPU, 16 Go)");
                unknown = Text.T("Paramètre écrit dans Semaphore {x}");
            }
            finally
            {
                CultureInfo.CurrentUICulture = culture;
            }

            Assert.Multiple(() =>
            {
                Assert.That(form, Does.Not.Contain("@p.Label").And.Not.Contain("@p.Help"), "libellé ou aide affiché sans T");
                Assert.That(form, Does.Contain("Tile(choice with { Label = T(choice.Label) })").And.Contain("T(c.Label)"));
                Assert.That((size, medium), Is.EqualTo(("Size", "Medium (6 vCPU, 16 GB)")));
                Assert.That(unknown, Is.EqualTo("Paramètre écrit dans Semaphore {x}"), "inconnu : tel quel");
            });
        }

        // <summary>Job finished "With warnings": the reason of each step in warning, in order, once each; nothing while it is running.</summary>
        void JobWarnings_WhenTheJobEndedWithWarnings_ShouldGiveEachReasonOnce()
        {
            JobStepDto[] steps =
            [
                new() { Index = 0, Label = "Évacuer", State = JobState.Warning, Message = "Ceph en HEALTH_WARN" },
                new() { Index = 1, Label = "Mettre à jour", State = JobState.Ok, Message = "OK" },
                new() { Index = 2, Label = "Ramener", State = JobState.Warning, Message = "Ceph en HEALTH_WARN" },
                new() { Index = 3, Label = "Contrôler", State = JobState.Warning }
            ];
            var job = new JobDto
            {
                Id = "j1", Tool = ToolIds.Evacuate, Title = "Maintenance", DatacenterId = "dc1", DatacenterName = "Labo", RequestedBy = "jules",
                StartedAt = DateTimeOffset.UnixEpoch, State = JobState.Warning, Steps = steps
            };

            Assert.Multiple(() =>
            {
                Assert.That(JobRules.Warnings(job).Select(s => s.Label), Is.EqualTo(new[] { "Évacuer" }));
                Assert.That(JobRules.Warnings(job with { State = JobState.Running }), Is.Empty, "en cours");
            });
        }

        // <summary>The page is only rebuilt if what the person sees or can do has changed, order of the lists irrelevant.</summary>
        void AccessChanges_WhenComparingTwoReads_ShouldSeeOnlyRealChanges()
        {
            var grant = new AccessGrant("vm.power", ScopeType.All, null, null);
            var before = new EffectiveAccessDto { PrincipalId = "user:1", Spaces = ["Infrastructure", "Labo"], Grants = [grant], DisplayName = "Karim" };

            Assert.Multiple(() =>
            {
                Assert.That(AccessChanges.Differs(before, before with { Spaces = ["Labo", "Infrastructure"], DisplayName = "Karim B." }), Is.False, "même droits");
                Assert.That(AccessChanges.Differs(before, before with { Grants = [grant, grant with { Capability = "vm.config" }] }), Is.True, "fonction donnée");
                Assert.That(AccessChanges.Differs(before, before with { Spaces = ["Labo"] }), Is.True, "espace retiré");
                Assert.That(AccessChanges.Differs(before, before with { Blocked = true }), Is.True, "bloqué");
                Assert.That(AccessChanges.Differs(before, null), Is.True, "droits illisibles");
            });
        }

        // <summary>Rights changed during a session: the forgotten cache notifies the open front ends, which reread theirs.</summary>
        void AccessResolverInvalidate_WhenRightsChange_ShouldTellTheOpenPages()
        {
            var notifier = Substitute.For<IHubNotifier>();
            var resolver = new AccessResolver(Substitute.For<IDbContextFactory<WilcoDbContext>>(), Substitute.For<IMemoryCache>(), Substitute.For<IRoleCatalog>(),
                Substitute.For<ISettingsService>(), notifier);

            resolver.Invalidate();

            notifier.Received(1).RightsChangedAsync();
        }
    }

    // A page whose code is in ".razor.cs" is read with it (markup then code).
    private static string Read(params string[] path)
    {
        var file = Path.Combine([RepositoryRoot(), .. path]);
        return ReadSource(file);
    }
}
