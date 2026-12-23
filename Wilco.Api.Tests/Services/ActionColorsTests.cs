using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Interface: each action keeps its color everywhere (<see cref="ActionTones" /> table). A button or menu entry
///     whose label starts with a verb of the table ("Restart the 12 VMs", "Stop…") carries the class of its color
///     (act-*), or, for a button that validates a dialog, the button color of the table (btn-success, btn-danger…). Icon-only button: its
///     aria-label or title is authoritative. Partly computed class (@…): its fixed part carries the color, or the expression goes through
///     ActionTones. Never a color made from a suffix ("inv-act-@tone": the inventory row bar got lost that way).
/// </summary>
[TestFixture]
public sealed partial class ActionColorsTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("OfLabel_WhenLabelStartsWithAVerb_ShouldGiveItsTone", OfLabel_WhenLabelStartsWithAVerb_ShouldGiveItsTone),
            ("ActionButtons_ShouldCarryTheColorOfTheirAction", ActionButtons_ShouldCarryTheColorOfTheirAction),
            ("Of_WhenDockerAction_ShouldMatchTheVmActions", Of_WhenDockerAction_ShouldMatchTheVmActions),
            ("AllStylesheets_WhenScanned_ShouldHoldNoLiteralColorOutsideTheme", AllStylesheets_WhenScanned_ShouldHoldNoLiteralColorOutsideTheme),
            ("ArmedSubmits_ShouldTakeTheToneOfTheirAction", ArmedSubmits_ShouldTakeTheToneOfTheirAction),
            ("ActionButtons_ShouldNeverBuildTheirColorFromASuffix", ActionButtons_ShouldNeverBuildTheirColorFromASuffix),
            ("Of_WhenPowerAction_ShouldMatchTheVmSheet", Of_WhenPowerAction_ShouldMatchTheVmSheet),
            ("OfLabel_WhenMigrateAndSnapshot_ShouldGiveDistinctColors", OfLabel_WhenMigrateAndSnapshot_ShouldGiveDistinctColors),
            ("Css_ForEveryTone_ShouldBeDefinedInTheStyleSheet", Css_ForEveryTone_ShouldBeDefinedInTheStyleSheet),
            ("MenuItems_ForEveryTone_ShouldGiveTheirTextAColor", MenuItems_ForEveryTone_ShouldGiveTheirTextAColor),
            ("DockerActions_ShouldNeverTakeTheirToneFromATranslatedLabel", DockerActions_ShouldNeverTakeTheirToneFromATranslatedLabel),
            ("""OfLabel_WhenNoVerbOfTheTable_ShouldBeNull ("Mettre sous HA")""", () => OfLabel_WhenNoVerbOfTheTable_ShouldBeNull("Mettre sous HA")),
            ("""OfLabel_WhenNoVerbOfTheTable_ShouldBeNull ("Mettre en maintenance")""", () => OfLabel_WhenNoVerbOfTheTable_ShouldBeNull("Mettre en maintenance")),
            ("""OfLabel_WhenNoVerbOfTheTable_ShouldBeNull ("Supprimerait")""", () => OfLabel_WhenNoVerbOfTheTable_ShouldBeNull("Supprimerait")),
            ("""OfLabel_WhenNoVerbOfTheTable_ShouldBeNull ("Ouvrir dans Proxmox")""", () => OfLabel_WhenNoVerbOfTheTable_ShouldBeNull("Ouvrir dans Proxmox")),
            ("""OfLabel_WhenNoVerbOfTheTable_ShouldBeNull ("")""", () => OfLabel_WhenNoVerbOfTheTable_ShouldBeNull("")));

        void OfLabel_WhenLabelStartsWithAVerb_ShouldGiveItsTone()
        {
            var faults = new List<string>();
            (string Label, ActionTone Expected)[] table =
            [
                ("Forcer l'arrêt", ActionTone.Force),
                ("Forcer le redémarrage", ActionTone.Yellow),
                ("Réinitialiser", ActionTone.ForceYellow),
                ("Redémarrer les 12 VM en marche", ActionTone.Yellow),
                ("Arrêter…", ActionTone.Red),
                ("Démarrer des VM…", ActionTone.Green),
                ("Rééquilibrer la RAM…", ActionTone.Green),
                ("Maintenance…", ActionTone.Navy),
                ("Migrer les 15 VM", ActionTone.Violet),
                ("Snapshot", ActionTone.Neutral),
                ("Supprimer le dernier", ActionTone.Pale),
                ("Supprimer le dernier de chacune", ActionTone.Pale),
                ("Revenir au dernier", ActionTone.Grey),
                ("Revenir au dernier de chacune", ActionTone.Grey),
                ("Revenir au dernier, puis supprimer", ActionTone.Slate),
                ("Revenir au dernier de chacune, puis supprimer", ActionTone.Slate),
                ("Supprimer…", ActionTone.Red),
                ("Supprimer la clé", ActionTone.Red),
                ("Mettre à jour", ActionTone.Blue),
                ("Mettre à jour le script", ActionTone.Blue),
            ];

            foreach (var (label, expected) in table)
            {
                var tone = ActionTones.OfLabel(label);
                if (tone != expected)
                    faults.Add($"« {label} » : attendu {expected}, obtenu {tone}");
            }

            Assert.That(faults, Is.Empty, string.Join("\n", faults));
        }

        void ActionButtons_ShouldCarryTheColorOfTheirAction()
        {
            var root = RepositoryRoot();
            var wrong = new List<string>();
            foreach (var file in RazorFiles(root))
            {
                var text = File.ReadAllText(file);
                foreach (Match element in Element().Matches(text))
                {
                    var attributes = element.Groups["attrs"].Value;
                    var label = Label(element.Groups["body"].Value, attributes);
                    if (attributes.Contains("data-tone=\"none\"", StringComparison.Ordinal) || ActionTones.OfLabel(label) is not { } tone
                        || Class().Match(attributes) is not { Success: true } css)
                        continue;
                    var classes = css.Groups[1].Value;
                    if (classes.Contains("ActionTones.", StringComparison.Ordinal))
                        continue;
                    if (!Accepts(tone, Expression().Replace(classes, " ").Split(' ', StringSplitOptions.RemoveEmptyEntries)))
                        wrong.Add($"{Path.GetRelativePath(root, file)} : « {label} » ({classes}) → {ActionTones.Css(tone)}");
                }
            }

            Assert.That(wrong, Is.Empty, "classe de la couleur de l'action (ActionTones.Css), ou bouton de fenêtre ActionTones.ConfirmButton ; "
                                         + "data-tone=\"none\" pour un bouton qui n'est pas une action (remettre les filtres) :" + Environment.NewLine
                                         + string.Join(Environment.NewLine, wrong));
        }

        void Of_WhenDockerAction_ShouldMatchTheVmActions()
        {
            var faults = new List<string>();
            (DockerAction Action, ActionTone Expected)[] table =
            [
                (DockerAction.Start, ActionTone.Green),
                (DockerAction.Stop, ActionTone.Red),
                (DockerAction.Kill, ActionTone.Force),
                (DockerAction.Restart, ActionTone.Yellow),
                (DockerAction.ForceRestart, ActionTone.Yellow),
                (DockerAction.Update, ActionTone.Blue),
                (DockerAction.Remove, ActionTone.Red),
            ];

            foreach (var (action, expected) in table)
            {
                var tone = ActionTones.Of(action);
                if (tone != expected)
                    faults.Add($"{action} : attendu {expected}, obtenu {tone}");
            }

            Assert.That(faults, Is.Empty, string.Join("\n", faults));
        }

        // <summary>
        // No hexadecimal color in proxmox.css or in the screen style sheets (.razor.css); colors live in
        // theme.css (light and dark), the rules only read tokens there. No exception. Same rule for the page markup
        // (.razor, comments removed) and for portail.css (replaces the screen guards one by one).
        // </summary>
        void AllStylesheets_WhenScanned_ShouldHoldNoLiteralColorOutsideTheme()
        {
            var root = RepositoryRoot();
            var web = Path.Combine(root, "Wilco.Web");
            var files = Directory.EnumerateFiles(web, "*.razor.css", SearchOption.AllDirectories)
                .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                            && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                .Concat(Directory.EnumerateFiles(Path.Combine(web, "wwwroot", "css"), "*.css")
                    .Where(f => !string.Equals(Path.GetFileName(f), "theme.css", StringComparison.Ordinal)))
                .Concat(Directory.EnumerateFiles(Path.Combine(root, "Wilco.Portail", "Ressources"), "portail.css"));
            var found = new List<string>();
            foreach (var file in files)
            {
                var lines = File.ReadAllLines(file);
                for (var i = 0; i < lines.Length; i++)
                    if (LiteralColor().IsMatch(CssComment().Replace(lines[i], "")))
                        found.Add($"{Path.GetRelativePath(root, file)}:{i + 1} : {lines[i].Trim()}");
            }

            // Markup: "#fff", rgb(…) hard-coded in a .razor (outside @* *@ comments and C# comment lines, outside "&#160;").
            foreach (var file in Directory.EnumerateFiles(web, "*.razor", SearchOption.AllDirectories)
                         .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                                     && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)))
            {
                var text = RazorCommentBlock().Replace(File.ReadAllText(file), "");
                var lines = text.Split('\n');
                for (var i = 0; i < lines.Length; i++)
                    if (!lines[i].TrimStart().StartsWith("//", StringComparison.Ordinal) && LiteralColorInMarkup().IsMatch(lines[i]))
                        found.Add($"{Path.GetRelativePath(root, file)} : {lines[i].Trim()}");
            }

            Assert.That(found, Is.Empty, "couleur en dur (hex, rgb, hsl) : la déplacer dans theme.css (jeton clair + sombre) et lire le jeton");
        }

        // <summary>
        // Main button of an armed dialog (ArmedSubmit): its color comes from Tone, which must give the dialog button of its verb
        // ("Delete": Tone="ActionTone.Red"), like a hand-written button.
        // </summary>
        void ArmedSubmits_ShouldTakeTheToneOfTheirAction()
        {
            var root = RepositoryRoot();
            var wrong = new List<string>();
            foreach (var file in RazorFiles(root))
            {
                foreach (Match element in ArmedSubmit().Matches(File.ReadAllText(file)))
                {
                    var attributes = element.Groups["attrs"].Value;
                    if (ActionTones.OfLabel(Label(element.Groups["body"].Value, attributes)) is not { } tone)
                        continue;
                    var given = ToneAttribute().Match(attributes) is { Success: true } m ? Enum.Parse<ActionTone>(m.Groups[1].Value) : ActionTone.Neutral;
                    if (ActionTones.ConfirmButton(given) != ActionTones.ConfirmButton(tone))
                        wrong.Add($"{Path.GetRelativePath(root, file)} : Tone {given} → {tone}");
                }
            }

            Assert.That(wrong, Is.Empty, string.Join(Environment.NewLine, wrong));
        }

        // <summary>
        // A color made from a computed suffix ("inv-act-@tone") escapes the table and gets lost when the style sheet changes names: that is
        // how Start, Shut down and Restart in the inventory row bar had turned navy. A button or link
        // that is not an action (status badge, tile) says so with data-tone="none".
        // </summary>
        void ActionButtons_ShouldNeverBuildTheirColorFromASuffix()
        {
            var root = RepositoryRoot();
            var wrong = new List<string>();
            foreach (var file in RazorFiles(root))
            {
                foreach (Match element in Element().Matches(File.ReadAllText(file)))
                {
                    var attributes = element.Groups["attrs"].Value;
                    if (!attributes.Contains("data-tone=\"none\"", StringComparison.Ordinal) && Class().Match(attributes) is { Success: true } css
                        && Suffix().IsMatch(css.Groups[1].Value))
                        wrong.Add($"{Path.GetRelativePath(root, file)} : {css.Groups[1].Value}");
                }
            }

            Assert.That(wrong, Is.Empty, "couleur d'action par ActionTones.Css(…), jamais « xxx-@tone » ; data-tone=\"none\" si ce n'est pas une "
                                         + "action :" + Environment.NewLine + string.Join(Environment.NewLine, wrong));
        }

        void Of_WhenPowerAction_ShouldMatchTheVmSheet()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ActionTones.Of(PowerAction.Start), Is.EqualTo(ActionTone.Green));
                Assert.That(ActionTones.Of(PowerAction.Shutdown), Is.EqualTo(ActionTone.Red));
                Assert.That(ActionTones.Of(PowerAction.Stop), Is.EqualTo(ActionTone.Force));
                Assert.That(ActionTones.Of(PowerAction.Reboot), Is.EqualTo(ActionTone.Yellow));
                Assert.That(ActionTones.Of(PowerAction.Reset), Is.EqualTo(ActionTone.ForceYellow));
                Assert.That(ActionTones.ConfirmButton(ActionTone.Blue), Is.EqualTo("btn-primary"));
                Assert.That(ActionTones.ConfirmButton(ActionTone.Red), Is.EqualTo("btn-danger"));
                Assert.That(ActionTones.ConfirmButton(ActionTone.Force), Is.EqualTo("btn-danger"));
                Assert.That(ActionTones.Css(PowerAction.Stop), Is.EqualTo("act-force"));
            });
        }

        // <summary>Migrate has its color (light purple), never that of Snapshot; Restart is yellow like Reset.</summary>
        void OfLabel_WhenMigrateAndSnapshot_ShouldGiveDistinctColors()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ActionTones.OfLabel("Migrer"), Is.Not.EqualTo(ActionTones.OfLabel("Snapshot")));
                Assert.That(ActionTones.Css(ActionTone.Violet), Is.EqualTo("act-violet"));
                Assert.That(ActionTones.OfLabel("Redémarrer"), Is.Not.EqualTo(ActionTones.OfLabel("Réinitialiser")), "Redémarrer plus léger que Réinitialiser");
                Assert.That(new[] { ActionTone.Pale, ActionTone.Grey, ActionTone.Slate }.Select(ActionTones.Css).Distinct().Count(), Is.EqualTo(3));
            });
        }

        // <summary>Each color of the table has its class in proxmox.css (a missing class leaves the button without color).</summary>
        void Css_ForEveryTone_ShouldBeDefinedInTheStyleSheet()
        {
            var css = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "wwwroot", "css", "proxmox.css"));
            Assert.Multiple(() =>
            {
                foreach (var tone in Enum.GetValues<ActionTone>())
                    Assert.That(css, Does.Contain($".{ActionTones.Css(tone)} {{"), tone.ToString());
            });
        }

        // <summary>
        // A menu entry has no solid background: each solid-background color (white on navy included) has its text rule in the menu,
        // otherwise the text stays white on the menu's white background.
        // </summary>
        void MenuItems_ForEveryTone_ShouldGiveTheirTextAColor()
        {
            var css = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "wwwroot", "css", "proxmox.css"));
            Assert.Multiple(() =>
            {
                foreach (var tone in new[] { ActionTone.Green, ActionTone.Red, ActionTone.Blue, ActionTone.Yellow, ActionTone.Navy, ActionTone.Violet })
                    Assert.That(css, Does.Match($@":is\(\.vm-more-item, \.gbar-menu-item, \.cw-item\)\.{ActionTones.Css(tone)} \{{ color:"), tone.ToString());
            });
        }

        // <summary>
        // Docker: the color of an action comes from the action (ActionTones.Of), never from its translated label ("Start" is not in the
        // table of verbs: the "⋯" menu and the confirmation turned neutral in English).
        // </summary>
        void DockerActions_ShouldNeverTakeTheirToneFromATranslatedLabel()
        {
            var root = RepositoryRoot();
            var files = Directory.GetFiles(Path.Combine(root, "Wilco.Web", "Pages", "Docker"), "*.razor")
                .Append(Path.Combine(root, "Wilco.Web", "Services", "DockerActionRunner.cs"));
            var wrong = files.Where(f => File.ReadAllText(f).Contains("ActionTones.OfLabel(", StringComparison.Ordinal))
                .Select(f => Path.GetRelativePath(root, f)).ToList();

            Assert.That(wrong, Is.Empty, "ActionTones.Of(action) ou ActionTones.Css(action) : " + string.Join(", ", wrong));
        }

        void OfLabel_WhenNoVerbOfTheTable_ShouldBeNull(string label) => Assert.That(ActionTones.OfLabel(label), Is.Null);
    }

    /// <summary>
    ///     Neutral: nothing colored. Otherwise: the act-* class of the color, or the dialog button of the table, solid or outlined
    ///     (secondary "Delete" of a dialog: btn-outline-danger).
    /// </summary>
    private static bool Accepts(ActionTone tone, IReadOnlyCollection<string> classes)
    {
        string[] colored = ["act-green", "act-red", "act-blue", "act-yellow", "act-navy", "act-violet", "act-pale", "act-grey", "act-slate", "act-force", "btn-success", "btn-danger", "btn-warning"];
        var confirm = ActionTones.ConfirmButton(tone);
        // Blue: a solid "btn-primary" is only allowed to validate a dialog (vm-dialog-primary); elsewhere act-blue (Set up, Import).
        if (tone == ActionTone.Blue && classes.Contains("btn-primary") && !classes.Contains("vm-dialog-primary") && !classes.Contains(ActionTones.Css(tone)))
            return false;
        return tone == ActionTone.Neutral
            ? !classes.Any(colored.Contains)
            : classes.Contains(ActionTones.Css(tone))
              || (classes.Contains("btn") && (classes.Contains(confirm) || classes.Contains(confirm.Replace("btn-", "btn-outline-", StringComparison.Ordinal))));
    }

    /// <summary>
    ///     Visible text of an element: tags and Razor expressions removed (a leading expression: unknown label); icon only: its
    ///     aria-label, otherwise its title.
    /// </summary>
    private static string Label(string body, string attributes)
    {
        var text = Tag().Replace(body, " ");
        text = Comment().Replace(text, " ");
        text = TranslatedLabel().Replace(text, "$1");
        text = Spaces().Replace(text, " ").Trim();
        if (text.Length > 0)
            return text;
        return AriaLabel().Match(attributes) is { Success: true } aria ? aria.Groups[1].Value
            : Title().Match(attributes) is { Success: true } title ? title.Groups[1].Value : "";
    }

    private static IEnumerable<string> RazorFiles(string root) =>
        Directory.GetFiles(Path.Combine(root, "Wilco.Web"), "*.razor", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal));

    [GeneratedRegex("""<(?<tag>button|a)\b(?<attrs>(?:[^>"]|"[^"]*")*)>(?<body>.*?)</\k<tag>>""", RegexOptions.Singleline)]
    private static partial Regex Element();

    [GeneratedRegex("""<ArmedSubmit\b(?<attrs>(?:[^>"]|"[^"]*")*)>(?<body>.*?)</ArmedSubmit>""", RegexOptions.Singleline)]
    private static partial Regex ArmedSubmit();

    [GeneratedRegex(@"\bTone=""ActionTone\.(\w+)""")]
    private static partial Regex ToneAttribute();

    [GeneratedRegex("""\bclass="([^"]*)"\s""")]
    private static partial Regex Class();

    [GeneratedRegex(@"\baria-label=""([^""]*)""")]
    private static partial Regex AriaLabel();

    [GeneratedRegex(@"\btitle=""([^""]*)""")]
    private static partial Regex Title();

    /// <summary>Razor expression in a class: @(…) (at most one nested pair of parentheses) or @Name.Call(…).</summary>
    [GeneratedRegex(@"@(?:\((?:[^()]|\([^()]*\))*\)|[A-Za-z_][\w.]*(?:\((?:[^()]|\([^()]*\))*\))?)")]
    private static partial Regex Expression();

    /// <summary>Class made from a computed suffix: "inv-act-@tone".</summary>
    [GeneratedRegex(@"[\w-]-@")]
    private static partial Regex Suffix();

    [GeneratedRegex("<[^>]*>")]
    private static partial Regex Tag();

    [GeneratedRegex(@"@\*.*?\*@", RegexOptions.Singleline)]
    private static partial Regex Comment();

    /// <summary>Translated label set by the markup: @T("Vérifier les droits") or @(T("Régler", x)); its French text is authoritative.</summary>
    [GeneratedRegex(@"@\(?T\(""([^""]*)""(?:,[^()]*)?\)\)?")]
    private static partial Regex TranslatedLabel();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"/\*.*?\*/")]
    private static partial Regex CssComment();

    [GeneratedRegex(@"#[0-9a-fA-F]{3,8}\b|\b(?:rgba?|hsla?)\(")]
    private static partial Regex LiteralColor();

    [GeneratedRegex(@"(?<![&\w])#[0-9a-fA-F]{3,8}\b|\b(?:rgba?|hsla?)\(")]
    private static partial Regex LiteralColorInMarkup();

    [GeneratedRegex(@"@\*.*?\*@", RegexOptions.Singleline)]
    private static partial Regex RazorCommentBlock();
}
