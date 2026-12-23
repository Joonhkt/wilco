using System.Text.RegularExpressions;
using Entities.Services;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     "Always little pictures": each button carries a small Bootstrap Icons icon before its text, and each key figure
///     tile its own. A command (btn-cmd class: start, stop, launch maintenance…) keeps the icon of its command, the
///     same on every page (<see cref="CommandIcons" />). Still allowed: the icon alone (btn-icon class, title or aria-label) and the
///     arrow after the text of a link that leads elsewhere (it serves as the icon). The following are not action buttons, and keep their
///     text alone: links in the text (btn-link) and the classes of <see cref="_NoIcon" />. Never a "+" before a text.
/// </summary>
[TestFixture]
public sealed partial class ButtonIconsTests
{
    /// <summary>
    ///     Menu items ("⋯", "More actions") and quick accesses of a client page: the icon of the command they carry, without
    ///     being btn-cmd buttons.
    /// </summary>
    private static readonly HashSet<string> _CommandItems = new(StringComparer.Ordinal) { "vm-more-item", "rt-menu-item", "cs-access-btn" };

    /// <summary>Action buttons styled without the btn class: an icon before their text, like a button.</summary>
    private static readonly HashSet<string> _ActionClasses = new(StringComparer.Ordinal)
    {
        "vm-more-item", "rt-menu-item"
    };

    /// <summary>Classes of a button (btn class) that is not an action button: its text stays alone, for the stated reason.</summary>
    private static readonly Dictionary<string, string> _NoIcon = new(StringComparer.Ordinal)
    {
        ["mw-seg-n"] = "choix du nombre de migrations en parallèle (Maintenance) : le chiffre seul",
    };

    /// <summary>Key figure tiles whose class ends neither in -tile nor in -kpi.</summary>
    private static readonly HashSet<string> _KpiTiles = new(StringComparer.Ordinal)
    {
        "itile", "rtile", "uc-item", "ceph-figure", "bj-counter", "kf", "dash-total", "pbs-figure", "health-count", "dcmap-metric"
    };

    /// <summary>Key figure tiles that are not links (rule: a key figure leads to what it counts), and why.</summary>
    /// <summary>Tile placed in a StatsEntry: the whole tile opens its stat, the link is carried by the wrapper.</summary>
    private static bool InsideStatsEntry(string markup, int index)
    {
        var open = markup.LastIndexOf("<StatsEntry ", index, StringComparison.Ordinal);
        return open >= 0 && markup.IndexOf("</StatsEntry>", open, StringComparison.Ordinal) is var close && close > index;
    }

    private static readonly Dictionary<string, string> _NotLinked = new(StringComparer.Ordinal)
    {
        ["flow-tile"] = "tuile Réseau ou Disques d'une VM : le clic est porté par la StatsEntry autour (sa stat dans le volet)",
        ["pbs-figure"] = "branche sans lien du composant PbsFigure : le lien (Href) se donne à chaque usage, vérifié comme pour StatCard",
        ["uc-item"] = "compteur des mises à jour dans la tuile de l'accueil des Rapports, cliquable par son lien de fond ; en haut du rapport, c'est un filtre (bouton)",
        ["itile"] = "carte d'une intégration (page Intégrations) : ses boutons Régler et Assistant, pas un chiffre qui mène à une liste",
        ["rtile"] = "carte du registre des clients (page Intégrations) : son bouton Assistant, pas un chiffre qui mène à une liste",
        ["dk-tile"] = "attributs SMART du disque montré dans la fenêtre Régler (Santé) : le disque est le sujet de la fenêtre, pas une liste à ouvrir",
        ["bj-counter"] = "compteurs du suivi d'un job : la liste de ses étapes est juste dessous (à relier)",
        ["op-tile"] = "tuiles de la page d'une opération : ses étapes et son journal sont juste dessous (à relier)",
        ["iso-tile"] = "tuiles de la page ISO : la liste est juste dessous (à relier)",
        ["lr-life-tile"] = "réglage de la durée de vie du labo (Paramètres du labo), pas un chiffre clé"
    };

    /// <summary>Files whose StatCards are not links, and why.</summary>
    private static readonly Dictionary<string, string> _StatCardsNotLinked = new(StringComparer.Ordinal)
    {
        ["LaboAll.razor"] = "jauges de RAM du labo, sans liste derrière (à relier aux plafonds)",
        ["LaboTemplates.razor"] = "chiffres des templates du labo : la matrice est juste dessous (à relier)",
        ["BackupRunPage.razor"] = "bilan d'un passage de sauvegarde : la liste des VM est juste dessous (à relier)"
    };

    /// <summary>Classes in -tile or -kpi that are not key figures: no icon required, for the stated reason.</summary>
    private static readonly Dictionary<string, string> _NotKpi = new(StringComparer.Ordinal)
    {
        ["choice-tile"] = "carte de choix d'un paramètre du formulaire d'un client (titre et détail), pas un chiffre",
        ["tm-tile"] = "case de la carte des VM qui tiennent le plus de RAM (widget) : son nom et sa taille, pas un chiffre clé",
        ["amap-tile"] = "fait de la carte des accès (TLS, port, jeton…), pas un chiffre"
    };

    /// <summary>
    ///     Labels of the command buttons and their icon: a button that carries one of these labels (outside an arrow link) is a command
    ///     button, with this icon before its text. Each one must exist in the markup (list kept up to date with the pages).
    /// </summary>
    private static readonly Dictionary<string, string> _Commands = new(StringComparer.Ordinal)
    {
        // VM life cycle (inventory, page, clients, lab).
        ["Démarrer"] = CommandIcons.Start,
        ["Arrêter"] = CommandIcons.Shutdown,
        ["Redémarrer"] = CommandIcons.Reboot,
        // VM operations.
        ["Migrer"] = CommandIcons.Migrate,
        ["Migrer vers"] = CommandIcons.Migrate,
        ["Sauvegarder"] = CommandIcons.Backup,
        ["Ctrl+Alt+Suppr"] = CommandIcons.SendKeys,
        ["Déconnecter"] = CommandIcons.Disconnect,
        ["Revenir au snapshot"] = CommandIcons.Rollback,
        ["Retirer de HA"] = CommandIcons.HaRemove,
        // Clients.
        ["Lancer"] = CommandIcons.Start,
        ["Déployer"] = CommandIcons.Deploy,
        ["Relancer le déploiement"] = CommandIcons.Relaunch,
        ["Abandonner"] = CommandIcons.Abandon,
        ["Détruire"] = CommandIcons.Destroy,
        // Jobs, tasks, maintenance, tools ("Run" of the maintenance wizard: see Clients).
        ["Maintenance"] = CommandIcons.Maintenance,
        ["Lancer sur"] = CommandIcons.Start,
        ["Interrompre"] = CommandIcons.Interrupt,
        ["Interrompre l'opération"] = CommandIcons.Interrupt,
        ["Continuer quand même"] = CommandIcons.ForceContinue,
        ["C'est fait"] = CommandIcons.StepDone,
        ["Passer"] = CommandIcons.StepSkip,
        // Infrastructure, health, integrations, PBS.
        ["Armer"] = CommandIcons.Arm,
        ["Rafraîchir"] = CommandIcons.Refresh,
        ["Relancer les vérifications"] = CommandIcons.Refresh,
        ["Revérifier les droits"] = CommandIcons.Refresh,
        ["Tester la connexion"] = CommandIcons.TestConnection,
        ["Tester"] = CommandIcons.TestIntegration,
        ["Épingler et retester"] = CommandIcons.PinCertificate,
        ["Remplacer et retester"] = CommandIcons.PinCertificate,
        // Labo.
        ["RDP"] = CommandIcons.Console,
        ["Revenir à l'état propre"] = CommandIcons.CleanState,
        ["Revenir"] = CommandIcons.CleanState,
        ["Prolonger"] = CommandIcons.Extend,
        ["Demander une prolongation aux administrateurs"] = CommandIcons.RequestExtension
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("RazorMarkup_ShouldGiveEveryKpiTileAnIconAndALink", RazorMarkup_ShouldGiveEveryKpiTileAnIconAndALink),
            ("RazorMarkup_ShouldGiveEveryStatCardAndPbsFigureAnIconAndALink", RazorMarkup_ShouldGiveEveryStatCardAndPbsFigureAnIconAndALink),
            ("RazorMarkup_ShouldGiveEveryButtonAnIconBeforeItsText", RazorMarkup_ShouldGiveEveryButtonAnIconBeforeItsText),
            ("Buttons_WhenSpinnerAndIconAreBranches_ShouldGiveTheIconAndTheLabel", Buttons_WhenSpinnerAndIconAreBranches_ShouldGiveTheIconAndTheLabel),
            ("IconOnlyButtons_WhenButtonHasOnlyAnIcon_ShouldReportItWithItsName", IconOnlyButtons_WhenButtonHasOnlyAnIcon_ShouldReportItWithItsName),
            ("RazorMarkup_ShouldGiveKnownCommandsTheirIcon", RazorMarkup_ShouldGiveKnownCommandsTheirIcon),
            ("IconsBeforeText_WhenIconIsTheOtherBranchOfTheSpinner_ShouldReportButton", IconsBeforeText_WhenIconIsTheOtherBranchOfTheSpinner_ShouldReportButton),
            ("Tiles_WhenIconIsDrawnByAFragmentOfTheFile_ShouldSeeIt", Tiles_WhenIconIsDrawnByAFragmentOfTheFile_ShouldSeeIt),
            ("IconsBeforeText_WhenIconAndLabelAreAlternatives_ShouldReportNothing", IconsBeforeText_WhenIconAndLabelAreAlternatives_ShouldReportNothing),
            ("IconsBeforeText_WhenIconPrecedesLabel_ShouldReportButton", IconsBeforeText_WhenIconPrecedesLabel_ShouldReportButton),
            ("Buttons_WhenCommandButtonHasItsIcon_ShouldGiveCommandLabelAndIcon", Buttons_WhenCommandButtonHasItsIcon_ShouldGiveCommandLabelAndIcon),
            ("IconsBeforeText_WhenSpinnerPrecedesLabel_ShouldReportNothing", IconsBeforeText_WhenSpinnerPrecedesLabel_ShouldReportNothing),
            ("RazorMarkup_ShouldShapeAndNameIconOnlyButtons", RazorMarkup_ShouldShapeAndNameIconOnlyButtons),
            ("Tiles_WhenTileIsALinkAButtonOrHasACoverLink_ShouldBeClickable", Tiles_WhenTileIsALinkAButtonOrHasACoverLink_ShouldBeClickable),
            ("Buttons_WhenArrowOrChevronFollowsLabel_ShouldMarkALinkThatNavigates", Buttons_WhenArrowOrChevronFollowsLabel_ShouldMarkALinkThatNavigates),
            ("IconsBeforeText_WhenLinkIsStyledAsButtonOrTab_ShouldReportLink", IconsBeforeText_WhenLinkIsStyledAsButtonOrTab_ShouldReportLink),
            ("Buttons_WhenLabelContinuesWithRazorExpression_ShouldKeepItsStaticStart", Buttons_WhenLabelContinuesWithRazorExpression_ShouldKeepItsStaticStart),
            ("IconOnlyButtons_WhenButtonHasALabel_ShouldReportNothing", IconOnlyButtons_WhenButtonHasALabel_ShouldReportNothing),
            ("IconsBeforeText_WhenIconIsAlone_ShouldReportNothing", IconsBeforeText_WhenIconIsAlone_ShouldReportNothing),
            ("Tiles_WhenTileNestsElementsOfTheSameTag_ShouldReadItToItsOwnEnd", Tiles_WhenTileNestsElementsOfTheSameTag_ShouldReadItToItsOwnEnd),
            ("RazorMarkup_ShouldNeverPutAPlusBeforeAButtonText", RazorMarkup_ShouldNeverPutAPlusBeforeAButtonText),
            ("RazorMarkup_ShouldGiveEveryCommandButtonAnIconBeforeItsText", RazorMarkup_ShouldGiveEveryCommandButtonAnIconBeforeItsText),
            ("IconsBeforeText_WhenArrowFollowsLabel_ShouldReportNothing", IconsBeforeText_WhenArrowFollowsLabel_ShouldReportNothing),
            ("IconsBeforeText_WhenRazorExpressionFollowsIcon_ShouldReportButton", IconsBeforeText_WhenRazorExpressionFollowsIcon_ShouldReportButton),
            ("IconsBeforeText_WhenLinkIsNotStyledAsButton_ShouldReportNothing", IconsBeforeText_WhenLinkIsNotStyledAsButton_ShouldReportNothing));

        void RazorMarkup_ShouldGiveEveryKpiTileAnIconAndALink()
        {
            var root = RepositoryRoot();
            var withoutIcon = new List<string>();
            var withoutLink = new List<string>();
            var exemptionsInUse = new HashSet<string>(StringComparer.Ordinal);
            foreach (var file in RazorFiles(root))
            {
                foreach (var tile in ButtonMarkup.Tiles(File.ReadAllText(file), IsTileClass))
                {
                    if (_NotKpi.ContainsKey(tile.Class))
                    {
                        exemptionsInUse.Add(tile.Class);
                        continue;
                    }

                    var where = $"{Path.GetRelativePath(root, file)}:{tile.Line} : {Shorten(tile.Snippet)}";
                    if (!tile.HasIcon)
                        withoutIcon.Add(where);
                    if (tile.Clickable)
                        continue;
                    if (_NotLinked.ContainsKey(tile.Class))
                        exemptionsInUse.Add(tile.Class);
                    else
                        withoutLink.Add(where);
                }
            }

            Assert.That(withoutIcon, Is.Empty, "tuile de chiffre clé sans petite icône : lui en donner une qui dit la mesure (Bootstrap Icons)");
            Assert.That(withoutLink, Is.Empty,
                "tuile de chiffre clé qui ne mène nulle part : un lien <a href> vers la liste filtrée qu'elle compte, ou vers son détail");
            Assert.That(_NotKpi.Keys.Concat(_NotLinked.Keys).Except(exemptionsInUse), Is.Empty, "exception devenue inutile : la retirer de la liste");
        }

        void RazorMarkup_ShouldGiveEveryStatCardAndPbsFigureAnIconAndALink()
        {
            var root = RepositoryRoot();
            var withoutIcon = new List<string>();
            var withoutLink = new List<string>();
            var exemptionsInUse = new HashSet<string>(StringComparer.Ordinal);
            foreach (var file in RazorFiles(root))
            {
                var markup = File.ReadAllText(file);
                foreach (Match card in StatCardRegex().Matches(markup))
                {
                    var attrs = card.Groups["attrs"].Value;
                    var where = $"{Path.GetRelativePath(root, file)}:{markup.AsSpan(0, card.Index).Count('\n') + 1}";
                    var end = card.Groups["self"].Value.Length > 0 ? -1 : markup.IndexOf("</StatCard>", card.Index, StringComparison.Ordinal);
                    if (!attrs.Contains("Icon=", StringComparison.Ordinal)
                        && (end < 0 || !markup.AsSpan(card.Index, end - card.Index).Contains("<IconContent>", StringComparison.Ordinal)))
                        withoutIcon.Add(where);
                    if (attrs.Contains("Href=", StringComparison.Ordinal) || attrs.Contains("OnClick=", StringComparison.Ordinal) || InsideStatsEntry(markup, card.Index))
                        continue;
                    if (_StatCardsNotLinked.ContainsKey(Path.GetFileName(file)))
                        exemptionsInUse.Add(Path.GetFileName(file));
                    else
                        withoutLink.Add(where);
                }
            }

            Assert.That(withoutIcon, Is.Empty, "StatCard ou PbsFigure sans Icon ni IconContent : l'icône par défaut ne dit rien de la mesure, lui donner la sienne");
            Assert.That(withoutLink, Is.Empty, "StatCard ou PbsFigure qui ne mène nulle part : Href vers la liste filtrée qu'elle compte ou son détail, ou OnClick qui filtre la page");
            Assert.That(_StatCardsNotLinked.Keys.Except(exemptionsInUse), Is.Empty, "exception devenue inutile : la retirer de la liste");
        }

        void RazorMarkup_ShouldGiveEveryButtonAnIconBeforeItsText()
        {
            var violations = new List<string>();
            var exemptionsInUse = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (file, button) in AllButtons(RepositoryRoot()).Where(b => b.Button.HasText && b.Button.IconsBeforeText.Count == 0 && !b.Button.Navigates))
            {
                var isButton = (button.Classes.Contains("btn") && !button.Classes.Contains("btn-link")) || button.Classes.Any(_ActionClasses.Contains);
                if (!isButton)
                    continue;
                var exemption = button.Classes.FirstOrDefault(_NoIcon.ContainsKey);
                if (exemption is not null)
                {
                    exemptionsInUse.Add(exemption);
                    continue;
                }

                violations.Add($"{file}:{button.Line} : {Shorten(button.Snippet)}");
            }

            Assert.That(violations, Is.Empty,
                "bouton sans petite icône devant son texte : lui en donner une qui dit l'action (Bootstrap Icons, à la taille du texte), " +
                "l'icône de sa commande pour une commande (CommandIcons)");
            Assert.That(_NoIcon.Keys.Except(exemptionsInUse), Is.Empty, "exception devenue inutile : la retirer de la liste");
        }

        void Buttons_WhenSpinnerAndIconAreBranches_ShouldGiveTheIconAndTheLabel()
        {
            var buttons = ButtonMarkup.Buttons("""
                <button class="btn btn-cmd btn-primary" disabled="@_Busy">
                    @if (_Busy)
                    {
                        <LoadingSpinner Inline/>
                    }
                    else
                    {
                        <i class="bi bi-play-fill" aria-hidden="true"></i>
                    }
                    Lancer
                </button>
                """);

            Assert.That(buttons[0].Label, Is.EqualTo("Lancer"));
            Assert.That(buttons[0].IconsBeforeText, Is.EqualTo(new[] { "bi-play-fill" }));
        }

        void IconOnlyButtons_WhenButtonHasOnlyAnIcon_ShouldReportItWithItsName()
        {
            var buttons = ButtonMarkup.IconOnlyButtons("""
                <button class="btn btn-sm btn-outline-danger btn-icon" title="Supprimer" aria-label="Supprimer"><i class="bi bi-trash"></i></button>
                <button class="btn btn-sm btn-outline-secondary" @onclick="RefreshAsync">
                    @if (_Loading)
                    {
                        <LoadingSpinner Inline/>
                    }
                    else
                    {
                        <i class="bi bi-arrow-clockwise"></i>
                    }
                </button>
                """);

            Assert.That(buttons.Select(b => (b.Line, b.Named)), Is.EqualTo(new[] { (1, true), (2, false) }));
            Assert.That(buttons[0].Classes, Does.Contain("btn-icon"));
        }

        void RazorMarkup_ShouldGiveKnownCommandsTheirIcon()
        {
            var violations = new List<string>();
            var labelsInUse = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (file, button) in AllButtons(RepositoryRoot()).Where(b => !b.Button.Navigates))
            {
                if (!_Commands.TryGetValue(button.Label, out var icon))
                    continue;
                labelsInUse.Add(button.Label);
                // A menu item or a quick access carries the same icon, without being a btn-cmd button.
                var shaped = button.IsCommand || button.Classes.Any(_CommandItems.Contains);
                if (!shaped || button.IconsBeforeText.Count == 0 || button.IconsBeforeText[0] != icon)
                    violations.Add($"{file}:{button.Line} : « {button.Label} » veut btn-cmd et {icon} devant son texte : {Shorten(button.Snippet)}");
            }

            Assert.That(violations, Is.Empty, "commande sans son icône : la même icône pour la même commande sur toutes les pages (CommandIcons)");
            Assert.That(_Commands.Keys.Except(labelsInUse), Is.Empty, "libellé de commande absent du markup : le retirer de la liste, ou corriger le libellé");
        }

        void IconsBeforeText_WhenIconIsTheOtherBranchOfTheSpinner_ShouldReportButton()
        {
            var findings = ButtonMarkup.IconsBeforeText("""
                <button class="btn btn-primary">
                    @if (_Busy)
                    {
                        <LoadingSpinner Inline/>
                    }
                    else
                    {
                        <i class="bi bi-key"></i>
                    }
                    Changer le mot de passe
                </button>
                """);

            Assert.That(findings, Has.Count.EqualTo(1));
        }

        void Tiles_WhenIconIsDrawnByAFragmentOfTheFile_ShouldSeeIt()
        {
            var tiles = ButtonMarkup.Tiles("""
                <div class="uc">
                    <div class="uc-item">@Body("ok", 3)</div>
                    <div class="vr-tile"><strong>3</strong><span>critiques</span></div>
                </div>
                @code {
                    private static RenderFragment Body(string tone, int value) => __builder =>
                    {
                        <span class="uc-ico"><i class="bi bi-check-lg"></i></span>
                        <strong>@value</strong>
                    };
                }
                """, c => c is "uc-item" or "vr-tile");

            Assert.That(tiles.Select(t => (t.Class, t.HasIcon)), Is.EqualTo(new[] { ("uc-item", true), ("vr-tile", false) }));
        }

        void IconsBeforeText_WhenIconAndLabelAreAlternatives_ShouldReportNothing()
        {
            var findings = ButtonMarkup.IconsBeforeText("""
                <button class="copy-btn">
                    @if (Compact && _State != CopyState.Failed)
                    {
                        <i class="bi bi-clipboard" aria-hidden="true"></i>
                    }
                    else
                    {
                        <span>@CurrentLabel</span>
                    }
                </button>
                """);

            Assert.That(findings, Is.Empty);
        }

        void IconsBeforeText_WhenIconPrecedesLabel_ShouldReportButton()
        {
            var findings = ButtonMarkup.IconsBeforeText("""
                <div>
                    <button class="btn btn-primary" @onclick="CreateAsync">
                        <i class="bi bi-plus-lg"></i> Créer l'environnement
                    </button>
                </div>
                """);

            Assert.That(findings, Has.Count.EqualTo(1));
            Assert.That(findings[0].Line, Is.EqualTo(2));
            Assert.That(findings[0].Classes, Is.EqualTo(new[] { "btn", "btn-primary" }));
            Assert.That(findings[0].IconsBeforeText, Is.EqualTo(new[] { "bi-plus-lg" }));
            Assert.That(findings[0].IsCommand, Is.False);
        }

        void Buttons_WhenCommandButtonHasItsIcon_ShouldGiveCommandLabelAndIcon()
        {
            var buttons = ButtonMarkup.Buttons("""
                <button class="btn btn-sm btn-cmd @(_Panel == BulkPanel.Migrate ? "btn-primary" : "btn-outline-primary")" @onclick="Toggle">
                    <i class="bi bi-arrow-left-right" aria-hidden="true"></i> Migrer…
                </button>
                """);

            Assert.That(buttons, Has.Count.EqualTo(1));
            Assert.That(buttons[0].IsCommand, Is.True);
            Assert.That(buttons[0].Label, Is.EqualTo("Migrer"));
            Assert.That(buttons[0].IconsBeforeText, Is.EqualTo(new[] { "bi-arrow-left-right" }));
            Assert.That(buttons[0].Navigates, Is.False);
        }

        void IconsBeforeText_WhenSpinnerPrecedesLabel_ShouldReportNothing()
        {
            var findings = ButtonMarkup.IconsBeforeText("""
                <button class="btn btn-primary" disabled="@_Busy">
                    @if (_Busy)
                    {
                        <LoadingSpinner Inline/>
                    }
                    Lancer
                </button>
                """);

            Assert.That(findings, Is.Empty);
        }

        void RazorMarkup_ShouldShapeAndNameIconOnlyButtons()
        {
            var root = RepositoryRoot();
            var violations = RazorFiles(root)
                .SelectMany(file => ButtonMarkup.IconOnlyButtons(File.ReadAllText(file))
                    .Where(b => !b.Named || !b.Classes.Contains("btn-icon"))
                    .Select(b => $"{Path.GetRelativePath(root, file)}:{b.Line} : {Shorten(b.Snippet)}"))
                .ToList();

            Assert.That(violations, Is.Empty,
                "bouton icône seule : classe btn-icon (gabarit carré de skin.css) et un nom, title ou aria-label (infobulle et lecteur d'écran)");
        }

        void Tiles_WhenTileIsALinkAButtonOrHasACoverLink_ShouldBeClickable()
        {
            var tiles = ButtonMarkup.Tiles("""
                <a class="vr-tile" href="?risk=kev"><strong>2</strong></a>
                <button type="button" class="uc-item" @onclick="Select"><strong>3</strong></button>
                <div class="rp-tile"><a class="rp-tile-cover" href="/reports/pra" aria-label="PRA"></a><strong>PRA</strong></div>
                <div class="pra-tile"><span>Quorum</span><strong>3 / 3</strong></div>
                """, c => c is "vr-tile" or "uc-item" or "rp-tile" or "pra-tile");

            Assert.That(tiles.Select(t => (t.Class, t.Clickable)),
                Is.EqualTo(new[] { ("vr-tile", true), ("uc-item", true), ("rp-tile", true), ("pra-tile", false) }));
        }

        void Buttons_WhenArrowOrChevronFollowsLabel_ShouldMarkALinkThatNavigates()
        {
            var buttons = ButtonMarkup.Buttons("""
                <a class="btn btn-outline-secondary btn-sm" href="@console">Console <i class="bi bi-arrow-up-right" aria-hidden="true"></i></a>
                <a class="btn btn-primary btn-sm" href="/lab/1">Demander une prolongation aux administrateurs <i class="bi bi-arrow-right" aria-hidden="true"></i></a>
                <button class="btn btn-outline-secondary btn-sm btn-cmd"><i class="bi bi-display" aria-hidden="true"></i> Console</button>
                """);

            Assert.That(buttons.Select(b => (b.Label, b.Navigates)),
                Is.EqualTo(new[] { ("Console", true), ("Demander une prolongation aux administrateurs", true), ("Console", false) }));
        }

        void IconsBeforeText_WhenLinkIsStyledAsButtonOrTab_ShouldReportLink()
        {
            var findings = ButtonMarkup.IconsBeforeText("""
                <a class="btn btn-link btn-sm" href="/pbs"><i class="bi bi-box-arrow-up-right"></i> PBS</a>
                <a class="tab-btn tab-active" href="/help"><i class="bi bi-hdd-rack"></i> Infrastructure</a>
                <a class="dc-tab" href="/noeud"><i class="bi bi-hdd-rack"></i> @other</a>
                """);

            Assert.That(findings.Select(f => f.Line), Is.EqualTo(new[] { 1, 2, 3 }));
        }

        void Buttons_WhenLabelContinuesWithRazorExpression_ShouldKeepItsStaticStart()
        {
            var buttons = ButtonMarkup.Buttons("""
                <button class="btn btn-cmd btn-primary"><i class="bi bi-archive"></i> Sauvegarder @SelectedGuests.Count VM</button>
                <button class="btn btn-lg btn-cmd btn-primary"><i class="bi bi-play-fill"></i> Lancer sur @_Selected.Count élément(s)</button>
                <button class="btn btn-primary">@(_Busy ? "Envoi…" : "Envoyer")</button>
                """);

            Assert.That(buttons.Select(b => b.Label), Is.EqualTo(new[] { "Sauvegarder", "Lancer sur", "" }));
        }

        void IconOnlyButtons_WhenButtonHasALabel_ShouldReportNothing()
        {
            var buttons = ButtonMarkup.IconOnlyButtons("""
                <a class="btn btn-link btn-sm" href="/jobs/1">Voir l'opération <i class="bi bi-arrow-right" aria-hidden="true"></i></a>
                <button class="btn btn-primary">@(_Busy ? "Envoi…" : "Envoyer")</button>
                <button class="dialog-close-btn" title="Fermer"><i class="bi bi-x-lg"></i></button>
                """);

            Assert.That(buttons, Is.Empty);
        }

        void IconsBeforeText_WhenIconIsAlone_ShouldReportNothing()
        {
            var findings = ButtonMarkup.IconsBeforeText("""
                <button class="btn btn-sm btn-outline-danger" title="Supprimer" aria-label="Supprimer"><i class="bi bi-trash"></i></button>
                <button class="btn btn-sm" title="Copier"><i class="bi bi-clipboard"></i><span class="visually-hidden">Copier</span></button>
                """);

            Assert.That(findings, Is.Empty);
        }

        void Tiles_WhenTileNestsElementsOfTheSameTag_ShouldReadItToItsOwnEnd()
        {
            var tiles = ButtonMarkup.Tiles("""
                <div class="pra-tile"><div class="pra-tile-head"><span>Quorum</span></div><strong>3 / 3</strong></div>
                <div class="other"><i class="bi bi-check"></i></div>
                """, c => c == "pra-tile");

            Assert.That(tiles.Single().HasIcon, Is.False);
        }

        void RazorMarkup_ShouldNeverPutAPlusBeforeAButtonText()
        {
            var violations = AllButtons(RepositoryRoot())
                .Where(b => b.Button.IconsBeforeText.Any(icon => icon.StartsWith("bi-plus", StringComparison.Ordinal)))
                .Select(b => $"{b.File}:{b.Button.Line} : {Shorten(b.Button.Snippet)}")
                .ToList();

            Assert.That(violations, Is.Empty, "« + » devant un texte : « Créer l'environnement », pas « + Créer l'environnement » (le plus n'est pas nécessaire)");
        }

        void RazorMarkup_ShouldGiveEveryCommandButtonAnIconBeforeItsText()
        {
            var violations = AllButtons(RepositoryRoot())
                .Where(b => b.Button.IsCommand && b.Button.IconsBeforeText.Count == 0)
                .Select(b => $"{b.File}:{b.Button.Line} : {Shorten(b.Button.Snippet)}")
                .ToList();

            Assert.That(violations, Is.Empty, "bouton btn-cmd sans icône devant son texte : lui donner l'icône de sa commande (CommandIcons), ou retirer btn-cmd");
        }

        void IconsBeforeText_WhenArrowFollowsLabel_ShouldReportNothing()
        {
            var findings = ButtonMarkup.IconsBeforeText("""
                <a class="btn btn-outline-secondary btn-sm" href="/reports">Rapports <i class="bi bi-arrow-right" aria-hidden="true"></i></a>
                """);

            Assert.That(findings, Is.Empty);
        }

        void IconsBeforeText_WhenRazorExpressionFollowsIcon_ShouldReportButton()
        {
            var findings = ButtonMarkup.IconsBeforeText("""<button class="btn"><i class="bi @Icon"></i> @Label</button>""");

            Assert.That(findings, Has.Count.EqualTo(1));
            Assert.That(findings[0].IconsBeforeText, Is.EqualTo(new[] { "bi @Icon" }));
        }

        void IconsBeforeText_WhenLinkIsNotStyledAsButton_ShouldReportNothing()
        {
            var findings = ButtonMarkup.IconsBeforeText("""<a href="/help"><i class="bi bi-question-circle"></i> Aide</a>""");

            Assert.That(findings, Is.Empty);
        }
    }

    private static bool IsTileClass(string token) =>
        token.EndsWith("-tile", StringComparison.Ordinal) || token.EndsWith("-kpi", StringComparison.Ordinal) || _KpiTiles.Contains(token);

    /// <summary>Key figure tile made by a component (StatCard, PbsFigure): its icon and its link are given at each use.</summary>
    [GeneratedRegex("""<(?:StatCard|PbsFigure)\b(?<attrs>(?:[^>"]|"[^"]*")*?)(?<self>/?)>""")]
    private static partial Regex StatCardRegex();

    private static string Shorten(string snippet) => snippet.Length <= 160 ? snippet : snippet[..160] + "…";

    private static IEnumerable<(string File, MarkupButton Button)> AllButtons(string root) =>
        RazorFiles(root).SelectMany(file => ButtonMarkup.Buttons(File.ReadAllText(file)).Select(button => (Path.GetRelativePath(root, file), button)));

    private static IEnumerable<string> RazorFiles(string root)
    {
        var separator = Path.DirectorySeparatorChar;
        return Directory.GetFiles(Path.Combine(root, "Wilco.Web"), "*.razor", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{separator}bin{separator}", StringComparison.Ordinal) && !f.Contains($"{separator}obj{separator}", StringComparison.Ordinal));
    }
}
