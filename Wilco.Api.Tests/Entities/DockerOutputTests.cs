using System.Text;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Real outputs of Docker 26 and Compose 2.26 (VM docker-demo1): containers, ports, labels, stacks, files of a stack.</summary>
[TestFixture]
public sealed class DockerOutputTests
{
    // docker ps -a --no-trunc --format '{{json .}}' (real excerpts, labels shortened).
    private const string Ps =
        """
        {"Command":"\"entrypoint.sh docker-php-entrypoint php -S [::]:8080 -t /var/www/html\"","CreatedAt":"2026-10-14 22:18:28 +0000 UTC","ID":"f52084862681817f13c3923671b92bb287779a01cdc6eaaf059eef763618e600","Image":"adminer","Labels":"com.docker.compose.config-hash=9fde,com.docker.compose.project.config_files=/opt/stacks/outils/compose.yaml,com.docker.compose.project=outils,com.docker.compose.project.working_dir=/opt/stacks/outils,com.docker.compose.service=adminer","LocalVolumes":"0","Mounts":"","Names":"outils-adminer-1","Networks":"outils_default","Ports":"0.0.0.0:8082->8080/tcp, :::8082->8080/tcp","RunningFor":"4 hours ago","Size":"19.1kB (virtual 123MB)","State":"running","Status":"Up 4 hours"}
        {"Command":"\"docker-entrypoint.sh redis-server\"","CreatedAt":"2026-10-14 22:18:28 +0000 UTC","ID":"1420b21377dc8c8672b868eebc43c04f913dd57df1b904d7fff2055d1ea06c9b","Image":"redis:7-alpine","Labels":"com.docker.compose.project.working_dir=/opt/stacks/outils,com.docker.compose.service=redis,com.docker.compose.project=outils","Names":"outils-redis-1","Ports":"6379/tcp","State":"exited","Status":"Exited (0) 2 minutes ago"}
        {"Command":"\"/whoami\"","ID":"70f2fbdc1359b2d9f7838391569419d0a55252a19bf1bcf52132855b036877b9","Image":"traefik/whoami","Labels":"com.docker.compose.service=whoami,org.opencontainers.image.description=Tiny Go webserver, prints OS information,com.docker.compose.project=web,com.docker.compose.project.working_dir=/opt/stacks/web","Names":"web-whoami-1","Ports":"0.0.0.0:8081->80/tcp, :::8081->80/tcp","State":"running","Status":"Up 4 hours"}
        {"ID":"aaaabbbbccccdddd","Image":"portainer/agent","Labels":"","Names":"agent","Ports":"","State":"running","Status":"Up 2 days"}
        pas du json
        """;

    // docker compose ls -a --format json (real).
    private const string Ls = """[{"Name":"outils","Status":"running(1), exited(1)","ConfigFiles":"/opt/stacks/outils/compose.yaml"},{"Name":"web","Status":"running(1)","ConfigFiles":"/opt/stacks/web/compose.yaml"}]""";

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("WithImages_ShouldMatchByRepositoryTagLatestOrId", WithImages_ShouldMatchByRepositoryTagLatestOrId),
            ("Reclaimed_WhenPruneOutput_ShouldSumImageAndBuildCacheTotals", () =>
            {
                Assert.That(DockerOutput.Reclaimed("Deleted Images:\ndeleted: sha256:ab\n\nTotal reclaimed space: 1.5GB\nID\tRECLAIMABLE\nx\t500MB\nTotal:\t500MB"),
                    Is.EqualTo(2_000_000_000L));
                Assert.That(DockerOutput.Reclaimed("Total reclaimed space: 0B\nTotal:\t0B"), Is.EqualTo(0L), "rien à libérer : 0, pas illisible");
                Assert.That(DockerOutput.Reclaimed("permission denied"), Is.Null);
            }),
            ("Stacks_ShouldMergeComposeLsContainersAndStackFolders", Stacks_ShouldMergeComposeLsContainersAndStackFolders),
            ("Stacks_WithSeveralOrDubiousComposeFiles_ShouldNotBeEditable", Stacks_WithSeveralOrDubiousComposeFiles_ShouldNotBeEditable),
            ("Files_ShouldDecodeComposeAndEnv_AndInputShouldRoundTrip", Files_ShouldDecodeComposeAndEnv_AndInputShouldRoundTrip),
            ("Bytes_ShouldReadDockerSizes", Bytes_ShouldReadDockerSizes),
            ("Containers_ShouldReadNameImageStateStackServiceAndShortId", Containers_ShouldReadNameImageStateStackServiceAndShortId),
            ("Stats_WhenSectionIsRead_ShouldGiveCpuAndMemoryOfEachContainer", Stats_WhenSectionIsRead_ShouldGiveCpuAndMemoryOfEachContainer),
            ("DockerDate_WhenRealFormat_ShouldKeepOffset", DockerDate_WhenRealFormat_ShouldKeepOffset),
            ("Split_ShouldCutTheThreeSections", Split_ShouldCutTheThreeSections),
            ("Containers_WhenPsHasCreatedAt_ShouldFillCreatedAt", Containers_WhenPsHasCreatedAt_ShouldFillCreatedAt),
            ("Ports_WhenRange_ShouldExpandWithinLimit", Ports_WhenRange_ShouldExpandWithinLimit),
            ("Split_WhenImagesSection_ShouldKeepItAndRead_ShouldAskForIt", Split_WhenImagesSection_ShouldKeepItAndRead_ShouldAskForIt),
            ("Stacks_WhenComposeLsIsUnreadable_ShouldUseContainerWorkingDirs", Stacks_WhenComposeLsIsUnreadable_ShouldUseContainerWorkingDirs),
            ("Stacks_WhenLabelsKeepATemporaryRevertOverride_ShouldStayEditableAndRunnable", Stacks_WhenLabelsKeepATemporaryRevertOverride_ShouldStayEditableAndRunnable),
            ("Stacks_WhenOnlyATemporaryOverrideIsListed_ShouldFallBackOnTheFolderComposeFile", Stacks_WhenOnlyATemporaryOverrideIsListed_ShouldFallBackOnTheFolderComposeFile),
            ("DisplayImage_WhenPinnedByDigest_ShouldShowTheTag", DisplayImage_WhenPinnedByDigest_ShouldShowTheTag),
            ("Ports_ShouldCountIpv4AndIpv6Once_AndKeepInternalPorts", Ports_ShouldCountIpv4AndIpv6Once_AndKeepInternalPorts),
            ("Labels_ShouldSplitOnlyBeforeAKey", Labels_ShouldSplitOnlyBeforeAKey),
            ("Stacks_WhenComposeLsIsUnreadable_ShouldTakeTheFilesFromTheContainerLabels", Stacks_WhenComposeLsIsUnreadable_ShouldTakeTheFilesFromTheContainerLabels),
            ("""ProjectName_ShouldFollowDockerCompose ("/opt/stacks/web", "web")""", () => ProjectName_ShouldFollowDockerCompose("/opt/stacks/web", "web")),
            ("""ProjectName_ShouldFollowDockerCompose ("/opt/stacks/Mon App/", "monapp")""", () => ProjectName_ShouldFollowDockerCompose("/opt/stacks/Mon App/", "monapp")),
            ("""ProjectName_ShouldFollowDockerCompose ("/srv/_outils", "outils")""", () => ProjectName_ShouldFollowDockerCompose("/srv/_outils", "outils")));

        void WithImages_ShouldMatchByRepositoryTagLatestOrId()
        {
            var images = DockerOutput.Images(ImagesText);
            var containers = new List<DockerContainerDto>
            {
                new() { Id = "1", Name = "a", Image = "nginx" },
                new() { Id = "2", Name = "b", Image = "ghcr.io/x/app:1.2" },
                new() { Id = "3", Name = "c", Image = "sha256:cccc3333" },
                new() { Id = "4", Name = "d", Image = "inconnue:9" },
                new() { Id = "5", Name = "e", Image = "nginx@sha256:abcd" },
                new() { Id = "6", Name = "f", Image = "nginx@sha256:ffff" }
            };

            var result = DockerOutput.WithImages(containers, images);

            Assert.Multiple(() =>
            {
                Assert.That(result[0].ImageCreatedAt, Is.EqualTo(new DateTimeOffset(2026, 10, 3, 11, 2, 41, TimeSpan.FromHours(2))));
                Assert.That(result[1].ImageCreatedAt, Is.EqualTo(new DateTimeOffset(2026, 9, 20, 8, 0, 0, TimeSpan.Zero)));
                Assert.That(result[2].ImageCreatedAt, Is.EqualTo(new DateTimeOffset(2026, 8, 1, 8, 0, 0, TimeSpan.Zero)));
                Assert.That(result[3].ImageCreatedAt, Is.Null);
                Assert.That(result[4].ImageCreatedAt, Is.EqualTo(new DateTimeOffset(2026, 10, 3, 11, 2, 41, TimeSpan.FromHours(2))));
                Assert.That(result[5].ImageCreatedAt, Is.Null);
                Assert.That(images.ContainsKey("<none>:<none>"), Is.False);
            });
        }

        void Stacks_ShouldMergeComposeLsContainersAndStackFolders()
        {
            var containers = DockerOutput.Containers(Ps);
            var stacks = DockerOutput.Stacks(Ls, containers, ["/opt/stacks/outils/compose.yaml", "/opt/stacks/neuve/docker-compose.yml"]);

            Assert.Multiple(() =>
            {
                Assert.That(stacks.Select(s => s.Name), Is.EqualTo(new[] { "neuve", "outils", "web" }));
                Assert.That(stacks.Single(s => s.Name == "outils") is
                    {
                        Directory: "/opt/stacks/outils", ComposeFile: "compose.yaml", Running: 1, Total: 2, State: DockerStackState.Partial,
                        ConfigFiles: ["/opt/stacks/outils/compose.yaml"]
                    }, Is.True);
                Assert.That(stacks.Single(s => s.Name == "neuve") is { State: DockerStackState.Empty, Editable: true, ComposeFile: "docker-compose.yml" }, Is.True,
                    "pile du dossier jamais démarrée");
                Assert.That(stacks.Single(s => s.Name == "web").State, Is.EqualTo(DockerStackState.Running));
            });
        }

        // <summary>
        // A stack with several files ("-f docker-compose.yml -f docker-compose.prod.yml") is not editable (the editor
        // overwrote the second one); its files are kept for the "-f" options of the actions. A doubtful path (space): no file retained.
        // </summary>
        void Stacks_WithSeveralOrDubiousComposeFiles_ShouldNotBeEditable()
        {
            const string ls = """
                              [{"Name":"app","Status":"running(1)","ConfigFiles":"/srv/app/docker-compose.yml,/srv/app/docker-compose.prod.yml"},
                               {"Name":"prod","Status":"running(1)","ConfigFiles":"/srv/prod/docker-compose.prod.yml"},
                               {"Name":"bizarre","Status":"running(1)","ConfigFiles":"/srv/mon app/compose.yaml"}]
                              """;
            var stacks = DockerOutput.Stacks(ls, [], []);

            Assert.Multiple(() =>
            {
                Assert.That(stacks.Single(s => s.Name == "app") is { Editable: false, Directory: "/srv/app", ConfigFiles.Count: 2 }, Is.True, "deux fichiers");
                Assert.That(stacks.Single(s => s.Name == "prod") is { Editable: true, ComposeFile: "docker-compose.prod.yml" }, Is.True, "fichier unique, nom libre");
                Assert.That(stacks.Single(s => s.Name == "bizarre") is { Editable: false, Directory: "", ConfigFiles.Count: 0 }, Is.True, "chemin refusé");
            });
        }

        void Files_ShouldDecodeComposeAndEnv_AndInputShouldRoundTrip()
        {
            const string compose = "services:\n  web:\n    image: nginx:alpine\n";
            const string env = "TAG=1.2\n";
            var output = $"file=compose.yaml {Convert.ToBase64String(Encoding.UTF8.GetBytes(compose))}\nenv={Convert.ToBase64String(Encoding.UTF8.GetBytes(env))}\n";

            Assert.Multiple(() =>
            {
                Assert.That(DockerOutput.Files(output, "compose.yaml"), Is.EqualTo(("compose.yaml", compose, env)));
                Assert.That(DockerOutput.Files(output, "docker-compose.prod.yml"), Is.Null, "un autre fichier que celui qui sera écrit");
                Assert.That(DockerOutput.Files("", "compose.yaml"), Is.Null);
                Assert.That(DockerOutput.FilesInput(compose, "").Split('\n').Select(l => Encoding.UTF8.GetString(Convert.FromBase64String(l))),
                    Is.EqualTo(new[] { compose, "", "" }), "deux lignes base64, la seconde vide pour un .env vide");
            });
        }

        void Bytes_ShouldReadDockerSizes()
        {
            var fautes = new List<string>();
            foreach (var (text, expected) in Bytes_ShouldReadDockerSizesCases)
            {
                try { Check(text, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({text}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string text, long? expected)
            {
                Assert.That(DockerOutput.Bytes(text), Is.EqualTo(expected));
            }
        }

        void Containers_ShouldReadNameImageStateStackServiceAndShortId()
        {
            var containers = DockerOutput.Containers(Ps);

            Assert.Multiple(() =>
            {
                Assert.That(containers.Select(c => c.Name), Is.EqualTo(new[] { "outils-adminer-1", "outils-redis-1", "web-whoami-1", "agent" }), "par pile puis par nom, sans pile à la fin");
                Assert.That(containers[0].Id, Is.EqualTo("f52084862681"));
                Assert.That((containers[1].State, containers[1].IsRunning, containers[1].Stack, containers[1].Service), Is.EqualTo(("exited", false, "outils", "redis")));
                Assert.That(containers[2].Stack, Is.EqualTo("web"), "une valeur d'étiquette avec une virgule ne coupe pas les suivantes");
                Assert.That(containers[3].Stack, Is.Null);
            });
        }

        void Stats_WhenSectionIsRead_ShouldGiveCpuAndMemoryOfEachContainer()
        {
            var raw = DockerOutput.Split($"##ps\n{Ps}\n##ls\n{Ls}\n##dirs\n##stats\n{Stats}\n");
            var containers = DockerOutput.WithStats(DockerOutput.Containers(raw.Containers), DockerOutput.Stats(raw.Stats));

            Assert.Multiple(() =>
            {
                Assert.That((containers[0].CpuPercent, containers[0].MemoryBytes), Is.EqualTo(((double?)0.12, (long?)13107200)));
                Assert.That(containers[1].CpuPercent, Is.Null, "arrêté : absent de docker stats");
                Assert.That((containers[2].CpuPercent, containers[2].MemoryBytes), Is.EqualTo(((double?)104.5, (long?)1288490189)), "plus d'un cœur");
                Assert.That((containers[3].CpuPercent, containers[3].MemoryBytes), Is.EqualTo(((double?)null, (long?)null)), "« -- » illisible");
            });
        }

        void DockerDate_WhenRealFormat_ShouldKeepOffset()
        {
            var date = DockerOutput.DockerDate("2026-10-12 09:14:03 +0200 CEST");

            Assert.Multiple(() =>
            {
                Assert.That(date, Is.EqualTo(new DateTimeOffset(2026, 10, 12, 9, 14, 3, TimeSpan.FromHours(2))));
                Assert.That(date!.Value.Offset, Is.EqualTo(TimeSpan.FromHours(2)));
                Assert.That(DockerOutput.DockerDate(""), Is.Null);
                Assert.That(DockerOutput.DockerDate("hier"), Is.Null);
            });
        }

        void Split_ShouldCutTheThreeSections()
        {
            var raw = DockerOutput.Split($"##ps\n{Ps}\n##ls\n{Ls}\n##dirs\n/opt/stacks/web/compose.yaml\nbruit\n");

            Assert.Multiple(() =>
            {
                Assert.That(DockerOutput.Containers(raw.Containers), Has.Count.EqualTo(4));
                Assert.That(raw.Stacks.Trim(), Is.EqualTo(Ls));
                Assert.That(raw.ComposeFiles, Is.EqualTo(new[] { "/opt/stacks/web/compose.yaml" }));
            });
        }

        void Containers_WhenPsHasCreatedAt_ShouldFillCreatedAt()
        {
            var containers = DockerOutput.Containers(Ps);

            Assert.Multiple(() =>
            {
                Assert.That(containers.First(c => c.Image == "redis:7-alpine" || c.Name.Contains("redis", StringComparison.Ordinal)).CreatedAt,
                    Is.EqualTo(new DateTimeOffset(2026, 10, 14, 22, 18, 28, TimeSpan.Zero)));
                Assert.That(containers.First(c => c.Id == "aaaabbbbcccc").CreatedAt, Is.Null);
            });
        }

        void Ports_WhenRange_ShouldExpandWithinLimit()
        {
            Assert.Multiple(() =>
            {
                Assert.That(DockerOutput.Ports("0.0.0.0:8000-8002->9000-9002/tcp").Select(DockerRules.PortLabel), Is.EqualTo(new[] { "8000→9000", "8001→9001", "8002→9002" }));
                Assert.That(DockerOutput.Ports("1000-65535/tcp"), Has.Count.EqualTo(16));
                Assert.That(DockerOutput.Ports("bidon, /tcp"), Is.Empty);
            });
        }

        void Split_WhenImagesSection_ShouldKeepItAndRead_ShouldAskForIt()
        {
            var raw = DockerOutput.Split("##ps\nx\n##images\n" + "{\"ID\":\"i\"}\n##stats\n");

            Assert.Multiple(() =>
            {
                Assert.That(raw.Images.Trim(), Is.EqualTo("{\"ID\":\"i\"}"));
                Assert.That(DockerCommands.Read("/opt/stacks").Script, Does.Contain("docker images --no-trunc"));
            });
        }

        void Stacks_WhenComposeLsIsUnreadable_ShouldUseContainerWorkingDirs()
        {
            var stacks = DockerOutput.Stacks("erreur", DockerOutput.Containers(Ps), [], DockerOutput.WorkingDirs(Ps));

            Assert.That(stacks.Select(s => (s.Name, s.Directory, s.Editable)),
                Is.EqualTo(new[] { ("outils", "/opt/stacks/outils", false), ("web", "/opt/stacks/web", false) }), "dossier connu, fichier compose inconnu");
        }

        void Ports_ShouldCountIpv4AndIpv6Once_AndKeepInternalPorts()
        {
            var ports = DockerOutput.Ports("0.0.0.0:8082->8080/tcp, :::8082->8080/tcp, 6379/tcp, 0.0.0.0:53->53/udp");

            Assert.That(ports.Select(DockerRules.PortLabel), Is.EqualTo(new[] { "53→53/udp", "6379", "8082→8080" }));
        }

        void Labels_ShouldSplitOnlyBeforeAKey()
        {
            var labels = DockerOutput.Labels("a=1,description=un, deux,com.docker.compose.project=web");

            Assert.That(labels, Is.EquivalentTo(new Dictionary<string, string> { ["a"] = "1", ["description"] = "un, deux", ["com.docker.compose.project"] = "web" }));
        }

        void Stacks_WhenComposeLsIsUnreadable_ShouldTakeTheFilesFromTheContainerLabels()
        {
            var stacks = DockerOutput.Stacks("erreur", DockerOutput.Containers(Ps), [], DockerOutput.WorkingDirs(Ps), DockerOutput.ConfigFiles(Ps));

            Assert.That(stacks.Select(s => (s.Name, s.ComposeFile, s.ConfigFiles.Count)), Is.EqualTo(new[] { ("outils", "compose.yaml", 1), ("web", "", 0) }));
        }

        // <summary>The rollback left "/tmp/tmp.XXXX" in the labels: no more editor, every action exiting with code 14.</summary>
        void Stacks_WhenLabelsKeepATemporaryRevertOverride_ShouldStayEditableAndRunnable()
        {
            foreach (var temporary in new[] { "/tmp/tmp.B0SPEr7sGA", "/tmp/wilco-revert.k3Zx9Q" })
            {
                var ls = $$"""[{"Name":"web","Status":"running(1)","ConfigFiles":"/opt/stacks/web/compose.yaml,{{temporary}}"}]""";
                var web = DockerOutput.Stacks(ls, [], []).Single();

                Assert.Multiple(() =>
                {
                    Assert.That(web.ConfigFiles, Is.EqualTo(new[] { "/opt/stacks/web/compose.yaml" }), temporary);
                    Assert.That((web.Directory, web.ComposeFile, web.Editable, web.Runnable), Is.EqualTo(("/opt/stacks/web", "compose.yaml", true, true)));
                    Assert.That(DockerOutput.ConfigPaths($"/opt/stacks/web/compose.yaml,{temporary}"), Is.EqualTo(new[] { "/opt/stacks/web/compose.yaml" }));
                });
            }

            Assert.That(DockerOutput.ConfigPaths("/opt/stacks/web/compose.yaml,/tmp/other/override.yaml"), Has.Count.EqualTo(2), "un autre fichier de /tmp reste");
        }

        void Stacks_WhenOnlyATemporaryOverrideIsListed_ShouldFallBackOnTheFolderComposeFile()
        {
            var ls = """[{"Name":"web","Status":"running(1)","ConfigFiles":"/tmp/tmp.B0SPEr7sGA"}]""";
            var web = DockerOutput.Stacks(ls, [], ["/opt/stacks/web/compose.yaml"]).Single();

            Assert.That((web.Directory, web.ComposeFile, web.Editable, web.ConfigFiles), Is.EqualTo(("/opt/stacks/web", "compose.yaml", true, new[] { "/opt/stacks/web/compose.yaml" })));
        }

        void DisplayImage_WhenPinnedByDigest_ShouldShowTheTag()
        {
            var digest = "@sha256:" + new string('b', 64);

            Assert.Multiple(() =>
            {
                Assert.That(DockerOutput.DisplayImage("nginx:1.20" + digest), Is.EqualTo("nginx:1.20"));
                Assert.That(DockerOutput.DisplayImage("registry:5000/app:2" + digest), Is.EqualTo("registry:5000/app:2"));
                Assert.That(DockerOutput.DisplayImage("nginx" + digest), Is.EqualTo("nginx" + digest), "sans étiquette : telle quelle");
                Assert.That(DockerOutput.DisplayImage("registry:5000/app" + digest), Is.EqualTo("registry:5000/app" + digest), "le port n'est pas une étiquette");
                Assert.That(DockerOutput.DisplayImage("nginx:1.20"), Is.EqualTo("nginx:1.20"));
                // Container stopped after Roll back, "nginx@sha256:…" without a tag: that of the local image.
                var images = $$"""{"Repository":"nginx","Tag":"1.20","Digest":"sha256:{{new string('b', 64)}}","ID":"sha256:{{new string('c', 64)}}"}""";
                Assert.That(DockerOutput.DisplayImage("nginx" + digest, DockerOutput.ImageTags(images)), Is.EqualTo("nginx:1.20"));
            });
        }

        void ProjectName_ShouldFollowDockerCompose(string directory, string expected) =>
            Assert.That(DockerOutput.ProjectName(directory), Is.EqualTo(expected));
    }

    // docker stats --no-stream --format '{{json .}}' (real, Docker 26).
    private const string Stats =
        """
        {"BlockIO":"0B / 0B","CPUPerc":"0.12%","Container":"f52084862681","ID":"f52084862681","MemPerc":"0.32%","MemUsage":"12.5MiB / 3.834GiB","Name":"outils-adminer-1","NetIO":"1.2kB / 0B","PIDs":"3"}
        {"BlockIO":"0B / 0B","CPUPerc":"104.50%","Container":"70f2fbdc1359","ID":"70f2fbdc1359","MemPerc":"31.30%","MemUsage":"1.2GiB / 3.834GiB","Name":"web-whoami-1","NetIO":"0B / 0B","PIDs":"9"}
        {"Name":"agent","CPUPerc":"--","MemUsage":"-- / --"}
        coupé {"Name":
        """;

    private static readonly (string text, long? expected)[] Bytes_ShouldReadDockerSizesCases =
    [
        ("0B", 0L),
        ("512KiB", 524288L),
        ("3.4kB", 3400L),
        ("12.5MiB ", 13107200L),
        ("2GB", 2000000000L),
        ("--", null),
        ("12 octets", null),
    ];

    private const string ImagesText =
        """
        {"Containers":"N/A","CreatedAt":"2026-10-03 11:02:41 +0200 CEST","CreatedSince":"4 weeks ago","Digest":"sha256:abcd","ID":"sha256:aaaa1111","Repository":"nginx","Tag":"latest"}
        {"Containers":"N/A","CreatedAt":"2026-09-20 08:00:00 +0000 UTC","ID":"sha256:bbbb2222","Repository":"ghcr.io/x/app","Tag":"1.2"}
        {"Containers":"N/A","CreatedAt":"2026-08-01 08:00:00 +0000 UTC","ID":"sha256:cccc3333","Repository":"<none>","Tag":"<none>"}
        pas du json
        """;
}
