using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Http;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Bell kept warm: a kept read is only served to the same view (person, rights, families, language…), and its background
///     reread, outside a request, keeps the person's rights (never "all").
/// </summary>
[TestFixture]
public sealed class BellViewKeyTests
{
    private static readonly IReadOnlySet<BellFamily> NoMute = new HashSet<BellFamily>();

    private static BellViewer Viewer(string owner = "u1", string datacenter = "dc1") => new(owner, $"{owner}@example.org",
        new HashSet<BellFamily> { BellFamily.Tasks, BellFamily.Vulnerabilities }, false, new ConnectivityViewer(false, new HashSet<string>(), false),
        new EffectiveAccessDto { PrincipalId = owner, Grants = [new AccessGrant(Capabilities.Infrastructure, ScopeType.Datacenter, datacenter, null)] },
        new AppUser(owner, $"{owner}@example.org", [], null, null));

    [Test]
    public void Of_WhenAnythingThatChangesTheLinesDiffers_ShouldNeverShareTheRead() =>
        Scenarios.Run(
            ("même vue, même clé", () =>
            {
                var (first, second) = (BellViewKey.Of(Viewer(), NoMute, 7, "fr-FR"), BellViewKey.Of(Viewer(), new HashSet<BellFamily>(), 7, "fr-FR"));
                Assert.That(first, Is.EqualTo(second));
            }),
            ("autre personne", () => Assert.That(BellViewKey.Of(Viewer("u2"), NoMute, 7, "fr-FR"), Is.Not.EqualTo(BellViewKey.Of(Viewer(), NoMute, 7, "fr-FR")))),
            ("autres droits", () => Assert.That(BellViewKey.Of(Viewer(datacenter: "dc2"), NoMute, 7, "fr-FR"),
                Is.Not.EqualTo(BellViewKey.Of(Viewer(), NoMute, 7, "fr-FR")))),
            ("famille coupée", () => Assert.That(BellViewKey.Of(Viewer(), new HashSet<BellFamily> { BellFamily.Vulnerabilities }, 7, "fr-FR"),
                Is.Not.EqualTo(BellViewKey.Of(Viewer(), NoMute, 7, "fr-FR")))),
            ("autre langue", () => Assert.That(BellViewKey.Of(Viewer(), NoMute, 7, "en-US"), Is.Not.EqualTo(BellViewKey.Of(Viewer(), NoMute, 7, "fr-FR")))),
            ("Voir comme (sans adresse) par un autre admin", () => Assert.That(BellViewKey.Of(Viewer() with { Email = null, User = new AppUser("a1", "a1@x", [], null, null) }, NoMute, 7, "fr-FR"),
                Is.Not.EqualTo(BellViewKey.Of(Viewer() with { Email = null, User = new AppUser("a2", "a2@x", [], null, null) }, NoMute, 7, "fr-FR")))),
            ("hors requête, sous As : le périmètre de la personne, pas tout", () =>
            {
                var access = new AccessContext(new HttpContextAccessor());
                Assert.That(access.Scope(Capabilities.Infrastructure).IsEverything, Is.True, "hors requête sans As : tout (traitement de fond)");
                using (access.As(Viewer().Access!))
                {
                    var scope = access.Scope(Capabilities.Infrastructure);
                    Assert.That(scope.IsEverything, Is.False);
                    Assert.That(scope.CoversDatacenter("dc1"), Is.True);
                    Assert.That(scope.CoversDatacenter("dc2"), Is.False);
                    Assert.That(access.Current?.PrincipalId, Is.EqualTo("u1"));
                }

                Assert.That(access.Current, Is.Null, "rendu au Dispose");
            }),
            ("sous As sans aucun droit : rien", () =>
            {
                var access = new AccessContext(new HttpContextAccessor());
                using (access.As(new EffectiveAccessDto { PrincipalId = "u1" }))
                    Assert.That(access.Scope(Capabilities.Infrastructure).IsEmpty, Is.True);
            }));
}
