using System.Text.RegularExpressions;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Loading spinner everywhere: a single
///     spinner, <c>LoadingSpinner</c> (artificial horizon, or theme image that tilts 45° to the left then to the right); what is checked in
///     the sources.
/// </summary>
[TestFixture]
public sealed partial class LoadingIndicatorTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Sources_WhenScanned_ShouldHoldNoBootstrapSpinner", Sources_WhenScanned_ShouldHoldNoBootstrapSpinner),
            ("Stylesheets_WhenScanned_ShouldHoldNoOtherTurningKeyframes", Stylesheets_WhenScanned_ShouldHoldNoOtherTurningKeyframes),
            ("Markup_WhenLoadingTextShown_ShouldCarryTheSharedIndicator", Markup_WhenLoadingTextShown_ShouldCarryTheSharedIndicator),
            ("Markup_WhenLoadingIconPulses_ShouldUseTheSharedIndicatorInstead", Markup_WhenLoadingIconPulses_ShouldUseTheSharedIndicatorInstead),
            ("Keyframes_WhenIndicatorRocks_ShouldSwingThirtyDegreesAtMostAndSettle", Keyframes_WhenIndicatorRocks_ShouldSwingThirtyDegreesAtMostAndSettle),
            ("Portal_WhenWaitingPillShown_ShouldDrawTheSameHorizon", Portal_WhenWaitingPillShown_ShouldDrawTheSameHorizon),
            ("Tokens_WhenDefined_ShouldHoldLightAndDarkInBothStylesheets", Tokens_WhenDefined_ShouldHoldLightAndDarkInBothStylesheets),
            ("Horizon_WhenDrawn_ShouldUseSpinnerTokensOnly", Horizon_WhenDrawn_ShouldUseSpinnerTokensOnly),
            ("RunningStates_WhenRendered_ShouldShowTheTurningArrows", RunningStates_WhenRendered_ShouldShowTheTurningArrows));

        void RunningStates_WhenRendered_ShouldShowTheTurningArrows()
        {
            // A "running" task, operation, job or
            // step carries <RunningIcon/> (the two arrows, turning on themselves, the same everywhere); the loading of a page or of an
            // area remains the horizon (LoadingSpinner).
            var web = Path.Combine(RepositoryRoot(), "Wilco.Web");
            var running = new[]
            {
                "Shared/Components/Proxmox/TaskStateIcon.razor", "Shared/Components/Proxmox/TaskStateBadge.razor", "Shared/Components/Proxmox/JobStateBadge.razor",
                "Shared/Components/Proxmox/JobTree.razor", "Shared/Components/Proxmox/JobStepLines.razor", "Shared/Components/Proxmox/TaskTray.razor",
                "Shared/Components/Proxmox/BulkJobProgress.razor", "Shared/Components/Layout/OperationsMenu.razor", "Shared/Components/Widgets/OngoingWidget.razor",
                "Shared/Components/Connectors/SemaphoreTaskBadge.razor", "Pages/Audit/AuditList.razor", "Pages/Vms/GuestRecentTasks.razor",
                "Pages/Clients/ClientSummaryTab.razor", "Pages/Clients/ClientRunLive.razor", "Pages/Tools/CpuBulkDialog.razor", "Pages/Tasks/TaskList.razor",
                "Pages/Tasks/OperationPage.razor"
            };
            var icon = ReadSource(Path.Combine(web, "Shared", "Components", "RunningIcon.razor"));
            var css = ReadSource(Path.Combine(web, "wwwroot", "css", "proxmox.css")).ReplaceLineEndings("\n");
            var rule = Regex.Match(css, @"\.running-icon \{(?<b>[^}]*)\}").Groups["b"].Value;

            Assert.Multiple(() =>
            {
                Assert.That(icon, Does.Contain("bi bi-arrow-repeat running-icon"), "les deux flèches de Bootstrap Icons");
                Assert.That(rule, Does.Contain("animation: app-spinner-tour"), "tourne sur elle-même, avec le seul tour complet de la feuille");
                Assert.That(css, Does.Contain(".running-icon { animation: none !important; }"), "mouvement réduit : immobile");
                foreach (var file in running)
                    Assert.That(ReadSource(Path.Combine(web, file.Replace('/', Path.DirectorySeparatorChar))), Does.Contain("<RunningIcon"), file + " : l'état « en cours » porte <RunningIcon/>");
            });
        }

        void Sources_WhenScanned_ShouldHoldNoBootstrapSpinner()
        {
            var offenders = Files(".razor", ".css", ".cs").Where(f => Regex.IsMatch(File.ReadAllText(f), @"spinner-(border|grow)")).Select(Relative).ToList();

            Assert.That(offenders, Is.Empty, "un seul indicateur : <LoadingSpinner/>\n" + string.Join("\n", offenders));
        }

        void Stylesheets_WhenScanned_ShouldHoldNoOtherTurningKeyframes()
        {
            var offenders = new List<string>();
            foreach (var file in Files(".css"))
                foreach (Match match in TurningKeyframes().Matches(File.ReadAllText(file)))
                    if (!match.Groups["name"].Value.StartsWith("app-spinner", StringComparison.Ordinal))
                        offenders.Add($"{Relative(file)} : {match.Groups["name"].Value}");

            Assert.That(offenders, Is.Empty, "une roue qui tourne = .app-spinner (LoadingSpinner, image du thème)\n" + string.Join("\n", offenders));
        }

        void Markup_WhenLoadingTextShown_ShouldCarryTheSharedIndicator()
        {
            var offenders = Files(".razor")
                .Where(f => !f.EndsWith("ThemeImportDialog.razor", StringComparison.Ordinal))
                .SelectMany(f => File.ReadAllLines(f).Select((line, i) => (f, line, i + 1)))
                .Where(x => x.line.Contains("@T(\"Chargement\")", StringComparison.Ordinal) && !x.line.Contains("LoadingSpinner", StringComparison.Ordinal) && !x.line.Contains("[Parameter]", StringComparison.Ordinal)
                            && !x.line.TrimStart().StartsWith("public string Message", StringComparison.Ordinal))
                .Select(x => $"{Relative(x.f)}:{x.Item3}")
                .ToList();

            Assert.That(offenders, Is.Empty, "un texte « Chargement » porte <LoadingSpinner Inline=\"true\" />\n" + string.Join("\n", offenders));
        }

        void Markup_WhenLoadingIconPulses_ShouldUseTheSharedIndicatorInstead()
        {
            var offenders = Files(".razor").Where(f => LoadingIconPulse().IsMatch(File.ReadAllText(f))).Select(Relative).ToList();

            Assert.That(offenders, Is.Empty, "une icône sablier ou flèche qui pulse comme chargement : <LoadingSpinner Inline=\"true\" />\n" + string.Join("\n", offenders));
        }

        void Keyframes_WhenIndicatorRocks_ShouldSwingThirtyDegreesAtMostAndSettle()
        {
            var css = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "wwwroot", "css", "proxmox.css")).ReplaceLineEndings("\n");

            Assert.Multiple(() =>
            {
                foreach (var name in new[] { "app-spinner-roulis", "app-spinner-bascule" })
                {
                    var body = Regex.Match(css, @"@keyframes " + name + @"\s*\{(?<b>(?:[^{}]*\{[^{}]*\})+)\s*\}", RegexOptions.Singleline).Groups["b"].Value;
                    var angles = Regex.Matches(body, @"rotate\((?<a>-?\d+)deg\)").Select(m => int.Parse(m.Groups["a"].Value, System.Globalization.CultureInfo.InvariantCulture)).ToList();
                    Assert.That(angles, Is.Not.Empty, name);
                    Assert.That(angles.Max(Math.Abs), Is.EqualTo(30), name + " : 30° au plus");
                    var swings = angles.Where(a => a != 0).Select(Math.Abs).ToList();
                    Assert.That(swings, Is.Ordered.Descending, name + " : chaque oscillation plus petite que la précédente");
                    Assert.That(swings.Distinct().Count(), Is.EqualTo(swings.Count), name + " : amplitudes toutes différentes");
                    Assert.That(angles.Last(), Is.EqualTo(0), name + " : finit à plat, puis recommence");
                }

                Assert.That(css, Does.Contain("animation: app-spinner-roulis 4.6s ease-in-out infinite;"));
                Assert.That(css, Does.Contain("@keyframes app-spinner-tour"), "« Tour complet » : seul tour complet de la feuille");
                Assert.That(Regex.Count(css, "rotate\\(360deg\\)"), Is.EqualTo(1), "un seul tour complet, celui de app-spinner-tour");
                Assert.That(css, Does.Contain("@media (prefers-reduced-motion: reduce) {\n    .app-spinner, .app-spinner .as-roulis, .app-spinner .as-tangage { animation: none !important; }"), "mouvement réduit : immobile");
                Assert.That(css, Does.Not.Contain("--spinner-tick"), "traits du bord : jeton de l'avion");
            });
        }

        void Portal_WhenWaitingPillShown_ShouldDrawTheSameHorizon()
        {
            var pages = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Portail", "PagesPortail.cs"));
            var css = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Portail", "Ressources", "portail.css"));

            Assert.Multiple(() =>
            {
                Assert.That(pages, Does.Contain("as-cadran as-roulis"));
                Assert.That(css, Does.Contain("@keyframes app-spinner-roulis"));
                Assert.That(css, Does.Contain("rotate(-30deg)"));
                Assert.That(css, Does.Contain("@keyframes app-spinner-tour"));
                Assert.That(Regex.Count(css, "360deg"), Is.EqualTo(1), "un seul tour complet : celui de « Tour complet »");
            });
        }

        void Tokens_WhenDefined_ShouldHoldLightAndDarkInBothStylesheets()
        {
            foreach (var path in new[] { new[] { "Wilco.Web", "wwwroot", "css", "theme.css" }, new[] { "Wilco.Portail", "Ressources", "theme.css" } })
            {
                var css = ReadSource(Path.Combine(new[] { RepositoryRoot() }.Concat(path).ToArray()));
                foreach (var token in new[] { "sky", "ground", "marker", "horizon", "plane" })
                    Assert.That(Regex.Count(css, "--spinner-" + token + ":"), Is.GreaterThanOrEqualTo(2), string.Join('/', path) + " : --spinner-" + token + " en clair et en sombre");
                Assert.That(css, Does.Not.Contain("--spinner-tick"));
            }
        }

        void Horizon_WhenDrawn_ShouldUseSpinnerTokensOnly()
        {
            var root = RepositoryRoot();
            // Any rule that paints the horizon (.app-spinner ... .as-*) or its component: --spinner-* token, never a hard-coded color.
            var offenders = new List<string>();
            foreach (var path in new[] { new[] { "Wilco.Web", "wwwroot", "css", "proxmox.css" }, new[] { "Wilco.Portail", "Ressources", "portail.css" } })
                foreach (var line in ReadSource(Path.Combine(new[] { root }.Concat(path).ToArray())).Split('\n').Where(l => l.Contains(".app-spinner", StringComparison.Ordinal)))
                    if (Regex.IsMatch(line, "(fill|stroke|background(-color)?|color)\\s*:") && !Regex.IsMatch(line, "(fill|stroke|background(-color)?|color)\\s*:\\s*(var\\(--spinner-|none|transparent)"))
                        offenders.Add(path[^1] + " : " + line.Trim());
            foreach (var file in new[] { Path.Combine(root, "Wilco.Web", "Shared", "Components", "LoadingSpinner.razor"), Path.Combine(root, "Wilco.Web", "Pages", "Reports", "LoadingRings.razor"),
                         Path.Combine(root, "Wilco.Web", "Pages", "Reports", "LoadingRings.razor.css"), Path.Combine(root, "Wilco.Portail", "PagesPortail.cs") })
                if (Regex.IsMatch(ReadSource(file), "(fill|stroke)=\\\\?\"#|#[0-9a-fA-F]{6}\\b"))
                    offenders.Add(Path.GetFileName(file) + " : couleur en dur");

            Assert.That(offenders, Is.Empty, "l'horizon prend ses couleurs des jetons --spinner-* (le thème les donne ou ThemeSpinnerColors les dérive)\n" + string.Join("\n", offenders));
        }

    }

    [GeneratedRegex(@"@keyframes\s+(?<name>[\w-]+)\s*\{[^@]*?rotate\(\s*360deg\s*\)", RegexOptions.Singleline)]
    private static partial Regex TurningKeyframes();

    [GeneratedRegex(@"bi-(arrow-repeat|hourglass(-split)?)\s+icon-pulse|icon-pulse\s+bi-(arrow-repeat|hourglass(-split)?)")]
    private static partial Regex LoadingIconPulse();

    private static IEnumerable<string> Files(params string[] extensions)
    {
        var root = RepositoryRoot();
        return new[] { "Wilco.Web", "Wilco.Portail" }
            .SelectMany(p => Directory.EnumerateFiles(Path.Combine(root, p), "*.*", SearchOption.AllDirectories))
            .Where(f => extensions.Any(e => f.EndsWith(e, StringComparison.Ordinal)))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal));
    }

    private static string Relative(string file) => Path.GetRelativePath(RepositoryRoot(), file);
}
