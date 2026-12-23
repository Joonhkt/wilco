using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class RouteNameTableTests
{
    private const string Cobalt = "d4cad791c8c9463c8e72e5f905bf859d";
    private const string Metz = "0b6f0f1e2d3c4b5a69788796a5b4c3d2";
    private const string Lyon = "5e6f7a8b9c0d1e2f3a4b5c6d7e8f9a0b";

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Segment_WhenTheNameIsUnique_ShouldGiveTheNameAndFindTheIdBack", Segment_WhenTheNameIsUnique_ShouldGiveTheNameAndFindTheIdBack),
            ("Of_WhenADeletedEndpointIsRecreatedWithTheSameName_ShouldGiveTheNameToTheNewOne", Of_WhenADeletedEndpointIsRecreatedWithTheSameName_ShouldGiveTheNameToTheNewOne),
            ("Segment_WhenTwoEndpointsShareTheName_ShouldKeepTheirIds", Segment_WhenTwoEndpointsShareTheName_ShouldKeepTheirIds),
            ("With_WhenADeletedEndpointIsRecreatedWithTheSameName_ShouldDropTheGhost", With_WhenADeletedEndpointIsRecreatedWithTheSameName_ShouldDropTheGhost),
            ("Of_WhenAnEndpointIsRenamed_ShouldFollowTheNewName", Of_WhenAnEndpointIsRenamed_ShouldFollowTheNewName),
            ("With_WhenAnEndpointIsRenamed_ShouldFollowTheNewName", With_WhenAnEndpointIsRenamed_ShouldFollowTheNewName),
            ("Of_WhenAnIdIsEmpty_ShouldIgnoreIt", Of_WhenAnIdIsEmpty_ShouldIgnoreIt),
            ("Segment_WhenUnknown_ShouldKeepTheId", Segment_WhenUnknown_ShouldKeepTheId),
            ("IdByNumber_WhenTheSegmentIsAServerNumber_ShouldGiveItsId", IdByNumber_WhenTheSegmentIsAServerNumber_ShouldGiveItsId),
            ("DatacenterUrlWithName_WhenTheNumberIsInThePath_ShouldSwapItForTheSlugAndKeepTheTail", DatacenterUrlWithName_WhenTheNumberIsInThePath_ShouldSwapItForTheSlugAndKeepTheTail));

        void DatacenterUrlWithName_WhenTheNumberIsInThePath_ShouldSwapItForTheSlugAndKeepTheTail()
        {
            Assert.Multiple(() =>
            {
                Assert.That(RouteNames.DatacenterUrlWithName("/datacenters/1/ceph?tab=osd#x", "1", "labo"), Is.EqualTo("/datacenters/labo/ceph?tab=osd#x"));
                Assert.That(RouteNames.DatacenterUrlWithName("/datacenters/1", "1", "labo"), Is.EqualTo("/datacenters/labo"));
                Assert.That(RouteNames.DatacenterUrlWithName("/datacenters/1/vms/101", "1", "labo"), Is.EqualTo("/datacenters/labo/vms/101"));
                Assert.That(RouteNames.DatacenterUrlWithName("/datacenters/2/ceph", "1", "labo"), Is.Null);
                Assert.That(RouteNames.DatacenterUrlWithName("/tasks?dc=1", "1", "labo"), Is.Null);
            });
        }

        void IdByNumber_WhenTheSegmentIsAServerNumber_ShouldGiveItsId()
        {
            global::Entities.Models.DatacenterDto[] servers =
            [
                new() { Id = Cobalt, Name = "pbs1", Number = 1, ApiUrl = "https://a", TokenId = "t" },
                new() { Id = Metz, Name = "pbs-demo2", Number = 2, ApiUrl = "https://b", TokenId = "t" }
            ];
            Assert.Multiple(() =>
            {
                Assert.That(RouteNames.IdByNumber(servers, "2"), Is.EqualTo(Metz));
                Assert.That(RouteNames.IdByNumber(servers, "3"), Is.Null);
                Assert.That(RouteNames.IdByNumber(servers, "pbs1"), Is.Null);
                Assert.That(RouteNames.IdByNumber(servers, "0"), Is.Null);
                Assert.That(RouteNames.IdByNumber(servers, null), Is.Null);
            });
        }

        void Segment_WhenTheNameIsUnique_ShouldGiveTheNameAndFindTheIdBack()
        {
            var table = RouteNameTable.Of([(Cobalt, "Cobalt"), (Metz, "Metz Paris Nord")]);

            Assert.Multiple(() =>
            {
                Assert.That(table.Segment(Cobalt), Is.EqualTo("cobalt"));
                Assert.That(table.Segment(Metz), Is.EqualTo("metz-paris-nord"));
                Assert.That(table.IdOf("cobalt"), Is.EqualTo(Cobalt));
                Assert.That(table.IdOf("Cobalt"), Is.EqualTo(Cobalt), "la casse ne compte pas");
                Assert.That(table.IdOf(Cobalt), Is.EqualTo(Cobalt), "l'ancienne adresse par identifiant marche toujours");
                Assert.That(table.IdOf("inconnu"), Is.Null);
            });
        }

        void Of_WhenADeletedEndpointIsRecreatedWithTheSameName_ShouldGiveTheNameToTheNewOne()
        {
            // "Lab" deleted (Cobalt) then recreated (Metz): the reread list no longer carries the old one, the name is not ambiguous.
            var before = RouteNameTable.Of([(Cobalt, "Labo")]);
            var table = RouteNameTable.Of([(Metz, "Labo")]);

            Assert.Multiple(() =>
            {
                Assert.That(before.IdOf("labo"), Is.EqualTo(Cobalt));
                Assert.That(table.Segment(Metz), Is.EqualTo("labo"));
                Assert.That(table.IdOf("labo"), Is.EqualTo(Metz));
                Assert.That(table.IdOf(Cobalt), Is.Null, "le datacenter supprimé n'est plus connu");
            });
        }

        void Segment_WhenTwoEndpointsShareTheName_ShouldKeepTheirIds()
        {
            var table = RouteNameTable.Of([(Cobalt, "Labo"), (Metz, "labo")]);

            Assert.Multiple(() =>
            {
                Assert.That(table.Segment(Cobalt), Is.EqualTo(Cobalt));
                Assert.That(table.Segment(Metz), Is.EqualTo(Metz));
                Assert.That(table.IdOf("labo"), Is.Null, "nom ambigu : aucune fiche ne le prend");
            });
        }

        void With_WhenADeletedEndpointIsRecreatedWithTheSameName_ShouldDropTheGhost()
        {
            var table = RouteNameTable.Of([(Cobalt, "Labo"), (Lyon, "Lyon")]).With([(Metz, "Labo")]);

            Assert.Multiple(() =>
            {
                Assert.That(table.IdOf("labo"), Is.EqualTo(Metz), "le nouveau « Labo » prend le nom, l'ancien ne le rend pas ambigu");
                Assert.That(table.IdOf(Cobalt), Is.Null);
                Assert.That(table.IdOf("lyon"), Is.EqualTo(Lyon), "un point d'accès hors du périmètre lu reste connu");
            });
        }

        void Of_WhenAnEndpointIsRenamed_ShouldFollowTheNewName()
        {
            var table = RouteNameTable.Of([(Cobalt, "Cobalt Lyon")]);

            Assert.Multiple(() =>
            {
                Assert.That(table.Segment(Cobalt), Is.EqualTo("cobalt-lyon"));
                Assert.That(table.IdOf("cobalt"), Is.Null, "l'ancien nom ne mène plus nulle part");
            });
        }

        void With_WhenAnEndpointIsRenamed_ShouldFollowTheNewName()
        {
            var table = RouteNameTable.Of([(Cobalt, "Cobalt")]).With([(Cobalt, "Cobalt Lyon")]);

            Assert.Multiple(() =>
            {
                Assert.That(table.Segment(Cobalt), Is.EqualTo("cobalt-lyon"));
                Assert.That(table.IdOf("cobalt"), Is.Null);
            });
        }

        void Of_WhenAnIdIsEmpty_ShouldIgnoreIt() =>
            Assert.That(RouteNameTable.Of([("", "Labo")]).IdOf("labo"), Is.Null);

        void Segment_WhenUnknown_ShouldKeepTheId() =>
            Assert.That(RouteNameTable.Empty.Segment(Cobalt), Is.EqualTo(Cobalt));
    }
}
