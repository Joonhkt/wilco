using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     English interface end to end: ratchet on the families of texts that escaped case-by-case lists (a French
///     text passed to T without a translation, a "0 group" counter, a reading reason or a setting logged in French).
/// </summary>
[TestFixture]
public sealed partial class EnglishCoverageTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("RazorChoices_WhenAnOperandIsFrench_ShouldPassThroughT", RazorChoices_WhenAnOperandIsFrench_ShouldPassThroughT),
            ("JobTexts_WhenWrittenInFrench_ShouldReadInEnglish", JobTexts_WhenWrittenInFrench_ShouldReadInEnglish),
            ("ToolPreviewItems_WhenBuiltByTheApi_ShouldTakeTheirTextsFromMessages", ToolPreviewItems_WhenBuiltByTheApi_ShouldTakeTheirTextsFromMessages),
            ("English_WhenAFrenchTextIsPassedToT_ShouldHaveATranslation", English_WhenAFrenchTextIsPassedToT_ShouldHaveATranslation),
            ("ReasonLists_WhenJoined_ShouldUseWordsSemicolon", ReasonLists_WhenJoined_ShouldUseWordsSemicolon),
            ("RazorInterpolations_WhenTheyHoldAFrenchWord_ShouldPassThroughT", RazorInterpolations_WhenTheyHoldAFrenchWord_ShouldPassThroughT),
            ("AuditEntityName_WhenASettingWasLoggedInFrench_ShouldShowItsEnglishLabel", AuditEntityName_WhenASettingWasLoggedInFrench_ShouldShowItsEnglishLabel),
            ("SettingDescriptions_WhenTheyQuoteALabel_ShouldQuoteItsEnglishLabel", SettingDescriptions_WhenTheyQuoteALabel_ShouldQuoteItsEnglishLabel),
            ("CountLabels_WhenShownNextToANumber_ShouldUseWordsOf", CountLabels_WhenShownNextToANumber_ShouldUseWordsOf),
            ("RazorMarkup_WhenALabelPrecedesAValue_ShouldTranslateTheColon", RazorMarkup_WhenALabelPrecedesAValue_ShouldTranslateTheColon),
            ("WordsN_WhenTheFrenchWordIsInvariable_ShouldGiveEnglishItsOwnPlural", WordsN_WhenTheFrenchWordIsInvariable_ShouldGiveEnglishItsOwnPlural),
            ("RazorAttributes_WhenTranslated_ShouldUseTheAtSign", RazorAttributes_WhenTranslated_ShouldUseTheAtSign),
            ("SurSeparator_WhenWrittenInTheInterface_ShouldPassThroughT", SurSeparator_WhenWrittenInTheInterface_ShouldPassThroughT),
            ("ErrorInLanguage_WhenTheReasonHasTwoValues_ShouldKeepBothInEnglish", ErrorInLanguage_WhenTheReasonHasTwoValues_ShouldKeepBothInEnglish),
            ("English_WhenAHealthExplanationIsShown_ShouldHaveATranslation", English_WhenAHealthExplanationIsShown_ShouldHaveATranslation),
            ("English_WhenAHealthSolutionButtonIsShown_ShouldHaveItsLabelAndHintTranslated", English_WhenAHealthSolutionButtonIsShown_ShouldHaveItsLabelAndHintTranslated),
            ("DiskEncryptionError_WhenReadInEachLanguage_ShouldFollowTheReader", DiskEncryptionError_WhenReadInEachLanguage_ShouldFollowTheReader),
            ("ErrorInLanguage_WhenTheMaintenanceKeyIsMissing_ShouldGiveTheReasonInEnglish", ErrorInLanguage_WhenTheMaintenanceKeyIsMissing_ShouldGiveTheReasonInEnglish),
            ("""WordsLabeled_WhenAReasonNamesItsObject_ShouldUseTheColonOfTheLanguage ("fr-FR", "pve-node-02 : RAM")""", () => WordsLabeled_WhenAReasonNamesItsObject_ShouldUseTheColonOfTheLanguage("fr-FR", "pve-node-02 : RAM")),
            ("""WordsLabeled_WhenAReasonNamesItsObject_ShouldUseTheColonOfTheLanguage ("en-GB", "pve-node-02: RAM")""", () => WordsLabeled_WhenAReasonNamesItsObject_ShouldUseTheColonOfTheLanguage("en-GB", "pve-node-02: RAM")),
            ("""WordsSemicolon_WhenReasonsAreJoined_ShouldUseTheSemicolonOfTheLanguage ("fr-FR", "RAM ; disque local")""", () => WordsSemicolon_WhenReasonsAreJoined_ShouldUseTheSemicolonOfTheLanguage("fr-FR", "RAM ; disque local")),
            ("""WordsSemicolon_WhenReasonsAreJoined_ShouldUseTheSemicolonOfTheLanguage ("en-GB", "RAM; disque local")""", () => WordsSemicolon_WhenReasonsAreJoined_ShouldUseTheSemicolonOfTheLanguage("en-GB", "RAM; disque local")),
            ("""CsvExport_WhenABooleanIsExported_ShouldWriteItInTheLanguage ("fr-FR", "oui")""", () => CsvExport_WhenABooleanIsExported_ShouldWriteItInTheLanguage("fr-FR", "oui")),
            ("""CsvExport_WhenABooleanIsExported_ShouldWriteItInTheLanguage ("en-GB", "yes")""", () => CsvExport_WhenABooleanIsExported_ShouldWriteItInTheLanguage("en-GB", "yes")),
            ("WordsOf_WhenZeroInEnglish_ShouldUseThePlural", WordsOf_WhenZeroInEnglish_ShouldUseThePlural),
            ("English_WhenATranslationMixesEnglishWordsWithAFrenchOne_ShouldBeTranslatedWhole", English_WhenATranslationMixesEnglishWordsWithAFrenchOne_ShouldBeTranslatedWhole),
            ("Grafana_WhenADashboardTitleIsShownOnTheSettingsPage_ShouldHaveItsEnglishTitle", Grafana_WhenADashboardTitleIsShownOnTheSettingsPage_ShouldHaveItsEnglishTitle));

        // <summary>
        // "Santé and bell : …": a French word left in an English sentence (outside quotes, {0} placeholders and names between angle brackets:
        // those quote a label, a piece of data or a command). A translation is done in full.
        // </summary>
        void English_WhenATranslationMixesEnglishWordsWithAFrenchOne_ShouldBeTranslatedWhole()
        {
            var mixed = Text.English
                .Select(t => (t.Key, Value: Regex.Replace(t.Value, "\"[^\"]*\"|“[^”]*”|`[^`]*`|<[^>]*>|\\{\\d+\\}", "")))
                .Where(t => EnglishStopWord().IsMatch(t.Value) && Regex.IsMatch(t.Value, "[éèêàçôûùœ]"))
                .Select(t => t.Key).ToList();

            Assert.That(mixed, Is.Empty, "traduction anglaise avec un mot français : à retraduire en entier dans Entities/Resources/Ui/en/*.json");
        }

        // <summary>The titles of the provided Grafana dashboards (embedded JSON files) are displayed through T in Settings › Observability: each has its English title.</summary>
        void Grafana_WhenADashboardTitleIsShownOnTheSettingsPage_ShouldHaveItsEnglishTitle()
        {
            var folder = Path.Combine(RepositoryRoot(), "Wilco.Api", "Modules", "Grafana", "Dashboards");
            var missing = Directory.GetFiles(folder, "*.json")
                .Select(f => System.Text.Json.JsonDocument.Parse(File.ReadAllText(f)).RootElement.GetProperty("title").GetString()!)
                .Where(title => FrenchMark().IsMatch(Text.WithoutContext(title)) && !Text.English.ContainsKey(title)).ToList();

            Assert.That(missing, Is.Empty, "titre de tableau Grafana sans traduction : à ajouter dans Entities/Resources/Ui/en/parametres.json");
        }

        // <summary>
        // French text hard-coded as an operand of a choice in the markup ("? "Masquer" :", "?? "inconnu"", "=> "injoignable""): it
        // stays in French in the English interface, T("Masquer"). A word is French as for interpolated texts; CSS classes,
        // routes and address parameters ("pra-tone-ok", "/lab/…", "&amp;vue=…"), quoted commands ("&lt;nœud&gt;") and @* *@ blocks pass.
        // </summary>
        void RazorChoices_WhenAnOperandIsFrench_ShouldPassThroughT()
        {
            // Short allow list: identifiers never displayed that look like a French word.
            string[] allowed =
            [
                "pra", // default tab of the reports (ReportsPage), in the address
                "liens" // value of the services' "?view=" (ServicesReport), in the address
            ];
            var root = RepositoryRoot();
            var french = FrenchOnlyWords();
            var left = ComponentFiles(root)
                .SelectMany(f => MarkupLines(f).Select(l => (File: f, l.Line, l.Text)))
                .SelectMany(l => ChoiceOperand().Matches(l.Text).Select(m => (l.File, l.Line, Literal: m.Groups["text"].Value)))
                .Where(t => !allowed.Contains(t.Literal) && !SortKey().IsMatch(t.Literal)
                            && LooseWord().Matches(Hole().Replace(t.Literal, " ")).Any(w => french.Contains(w.Value.ToLowerInvariant())))
                .Select(t => $"{Path.GetRelativePath(root, t.File)}:{t.Line} : {t.Literal}")
                .ToList();

            Assert.That(left, Is.Empty, "texte français en dur dans un choix du markup : T(\"…\") et sa traduction dans Entities/Resources/Ui/en/*.json");
        }

        // <summary>
        // Job titles, subtasks and steps: written in French at creation, they are read back in English. Each Messages text
        // used for them, rendered with values, is recognized and rendered in English as one of the keys that give that same French
        // ("Arrêter {0}": "Stop" or "Shut down").
        // </summary>
        void JobTexts_WhenWrittenInFrench_ShouldReadInEnglish()
        {
            object[] values = ["web-01", "pve-node-02", "17", "env1", "pbs1", "local-lvm", "x7", "x8"];
            var set = Messages.ResourceManager.GetResourceSet(CultureInfo.InvariantCulture, true, true)!;
            var rendered = set.Cast<System.Collections.DictionaryEntry>().Select(e => (string)e.Key)
                .Where(k => JobTextKey().IsMatch(k) && !k.StartsWith("Mcp_", StringComparison.Ordinal))
                .Select(k => (Key: k, French: Render(Languages.French, k, values), English: Render(Languages.English, k, values)))
                .Where(r => r.French is not null && r.English is not null && r.French != r.English)
                .ToList();
            var english = rendered.ToLookup(r => r.French!, r => r.English!, StringComparer.Ordinal);

            var missed = rendered
                .Select(r => (r.Key, r.French, Got: LanguageScope.Render(Languages.French, () => ResourceTexts.InEachLanguage(r.French))?.GetValueOrDefault(Languages.English)))
                .Where(r => r.Got is null || !english[r.French!].Contains(r.Got, StringComparer.Ordinal))
                .Select(r => $"{r.Key} : {r.French} → {r.Got ?? "non reconnu"}")
                .ToList();

            Assert.That(rendered, Has.Count.GreaterThan(200));
            Assert.That(missed, Is.Empty);
        }

        // <summary>Preview of a tool (Evacuate, Give back, Rebalance, Move disks): "Current" and "Proposed" columns written by the API, never hard-coded.</summary>
        void ToolPreviewItems_WhenBuiltByTheApi_ShouldTakeTheirTextsFromMessages()
        {
            var source = File.ReadAllLines(Path.Combine(RepositoryRoot(), "Wilco.Api", "Services", "ToolsService.cs"));
            var hardCoded = source.Select((line, i) => (Line: i + 1, Text: line))
                .Where(l => l.Text.Contains("Item(", StringComparison.Ordinal) && HardCodedFrench().IsMatch(l.Text))
                .Select(l => $"ToolsService.cs:{l.Line} : {l.Text.Trim()}")
                .ToList();

            using var _ = new CultureScope(Languages.EnglishCulture);
            Assert.Multiple(() =>
            {
                Assert.That(hardCoded, Is.Empty);
                Assert.That(string.Format(CultureInfo.CurrentCulture, Messages.Tool_Item_OnNodeUsed, "pve-node-01", "2 GB"), Is.EqualTo("on pve-node-01 · 2 GB used"));
                Assert.That(Messages.Tool_Item_StaysPut, Is.EqualTo("stays put"));
            });
        }

        // <summary>
        // Every French text passed to T (or to a parameter translated by its component: Label, AllLabel, AriaLabel, Placeholder) has its
        // translation: without it, it stays in French in the English interface ("publique", "Aucun droit…", "Vues du planificateur"). A text
        // identical in both languages ("VNet", "Proxmox VE {0}") has no accent or common French word ("Voir", "Ajouter", "Compte"…) and passes without an entry.
        // </summary>
        void English_WhenAFrenchTextIsPassedToT_ShouldHaveATranslation()
        {
            var root = RepositoryRoot();
            var missing = Files(root, "Wilco.Web", "*.razor").Concat(Files(root, "Wilco.Web", "*.cs")).Concat(Files(root, "Entities", "*.cs"))
                .SelectMany(f => File.ReadAllLines(f).Select((line, i) => (File: f, Line: i + 1, Text: line)))
                .Where(l => !IsComment(l.Text))
                .SelectMany(l => TCall().Matches(l.Text).Concat(l.File.EndsWith(".razor", StringComparison.Ordinal) ? ComponentText().Matches(l.Text) : [])
                    .Select(m => (l.File, l.Line, French: Regex.Unescape(m.Groups["text"].Value))))
                .Where(t => FrenchMark().IsMatch(Text.WithoutContext(t.French)) && !Text.English.ContainsKey(t.French))
                .Select(t => $"{Path.GetRelativePath(root, t.File)}:{t.Line} : {t.French}")
                .Distinct()
                .ToList();

            Assert.That(missing, Is.Empty, "texte français sans traduction : à ajouter dans Entities/Resources/Ui/en/*.json");
        }

        // <summary>
        // French-style " ;" hard-coded in a list of reasons ("a ; b" in English): Words.Semicolon. Still allowed are audit details
        // and logs written in French, and input formats ("oui=Oui ; non=Non").
        // </summary>
        void ReasonLists_WhenJoined_ShouldUseWordsSemicolon()
        {
            var root = RepositoryRoot();
            string[] allowed = ["ClusterConfigParsers.cs", "ClientOperationRules.cs", "SignInService.cs", "AuditCsv.cs", "NetworkService.cs"];
            var glued = Files(root, "Wilco.Web", "*.razor").Concat(Files(root, "Wilco.Web", "*.cs")).Concat(Files(root, "Entities", "*.cs"))
                .Concat(Files(root, "Wilco.Api", "*.cs"))
                .Where(f => !allowed.Contains(Path.GetFileName(f)))
                .SelectMany(f => File.ReadAllLines(f).Select((line, i) => (File: f, Line: i + 1, Text: line)))
                .Where(l => !IsComment(l.Text) && l.Text.Contains("\" ; \"", StringComparison.Ordinal))
                .Select(l => $"{Path.GetRelativePath(root, l.File)}:{l.Line} : {l.Text.Trim()}")
                .ToList();

            Assert.That(glued, Is.Empty, "« ; » à la française en dur : Words.Semicolon");
        }

        // <summary>
        // Interpolated markup text that keeps a French word ("noyau {0}" of the datacenter page, "groupe {g}", "secours {i}"): it
        // stays in French in the English interface, T("noyau {0}", …). A word is French if it appears in translated texts and never
        // in their translations; routes ("/…") and file names ("disques-{nœud}") pass.
        // </summary>
        void RazorInterpolations_WhenTheyHoldAFrenchWord_ShouldPassThroughT()
        {
            var root = RepositoryRoot();
            var french = FrenchOnlyWords();
            var left = ComponentFiles(root)
                .SelectMany(f => File.ReadAllLines(f).Select((line, i) => (File: f, Line: i + 1, Text: line)))
                .Where(l => !IsComment(l.Text))
                .SelectMany(l => Interpolation().Matches(l.Text).Select(m => (l.File, l.Line, Literal: Hole().Replace(m.Groups["body"].Value, " "))))
                .Where(t => !t.Literal.StartsWith('/') && LooseWord().Matches(t.Literal).Any(w => french.Contains(w.Value.ToLowerInvariant())))
                .Select(t => $"{Path.GetRelativePath(root, t.File)}:{t.Line} : {t.Literal.Trim()}")
                .ToList();

            Assert.That(left, Is.Empty, "mot français dans un texte interpolé : T(\"mot {0}\", …) et sa traduction dans Entities/Resources/Ui/en/*.json");
        }

        void AuditEntityName_WhenASettingWasLoggedInFrench_ShouldShowItsEnglishLabel()
        {
            var setting = new AuditEntryDto { Action = AuditActions.SettingUpdate, EntityType = AuditEntityTypes.Setting, EntityId = "securite.armement.duree", EntityName = "Durée de l'armement d'un datacenter de production" };
            var vm = new AuditEntryDto { EntityType = AuditEntityTypes.VirtualMachine, EntityId = "100", EntityName = "Durée" };
            using var _ = new CultureScope(Languages.EnglishCulture);

            Assert.Multiple(() =>
            {
                Assert.That(AuditDisplay.EntityName(setting), Is.EqualTo("Arming duration of a production datacenter"));
                Assert.That(AuditDisplay.EntityName(vm), Is.EqualTo("Durée"), "un nom de VM reste tel quel");
            });
        }

        // <summary>
        // Settings in English: a description that quotes a button or a title ("Relire Ceph") quotes it as the English interface does
        // ("Reread Ceph"), never translated separately ("Read Ceph again").
        // </summary>
        void SettingDescriptions_WhenTheyQuoteALabel_ShouldQuoteItsEnglishLabel()
        {
            var settings = Text.Files(typeof(Text).Assembly).Single(f => f.Key.EndsWith("parametres.json", StringComparison.Ordinal)).Value;
            var mismatched = settings
                .SelectMany(e => QuotedLabel().Matches(e.Key).Select(m => (French: e.Key, English: e.Value, Label: m.Groups["label"].Value)))
                .Where(q => Text.English.TryGetValue(q.Label, out var label)
                            && !q.English.Contains($"\"{label}\"", StringComparison.Ordinal) && !q.English.Contains($"“{label}”", StringComparison.Ordinal))
                .Select(q => $"« {q.Label} » ({Text.English[q.Label]}) : {q.English}")
                .ToList();

            Assert.That(mismatched, Is.Empty, "libellé cité autrement que dans l'interface : Entities/Resources/Ui/en/parametres.json");
        }

        // <summary>A counter agreed by hand ("n > 1 ? plural : singular") displays "0 group" in English: Words.Of makes 0 plural.</summary>
        void CountLabels_WhenShownNextToANumber_ShouldUseWordsOf()
        {
            var root = RepositoryRoot();
            var manual = ComponentFiles(root)
                .SelectMany(f => File.ReadAllLines(f).Select((line, i) => (File: f, Line: i + 1, Text: line)))
                .Where(l => ManualCountLabel().IsMatch(l.Text))
                .Select(l => $"{Path.GetRelativePath(root, l.File)}:{l.Line} : {l.Text.Trim()}")
                .ToList();

            Assert.That(manual, Is.Empty, "compteur accordé à la main : Words.Of(n, T(\"singulier\"), T(\"pluriel\"))");
        }

        // <summary>"Label : value" hard-coded in the markup keeps the French space before the colon in English ("Node pve-node-02 : …"):
        // T(" : ") or T("{0} : ", …).</summary>
        void RazorMarkup_WhenALabelPrecedesAValue_ShouldTranslateTheColon()
        {
            var root = RepositoryRoot();
            var glued = ComponentFiles(root)
                .SelectMany(f => File.ReadAllLines(f).Select((line, i) => (File: f, Line: i + 1, Text: line)))
                .Where(l => !IsComment(l.Text) && FrenchColon().IsMatch(l.Text))
                .Select(l => $"{Path.GetRelativePath(root, l.File)}:{l.Line} : {l.Text.Trim()}")
                .ToList();

            Assert.That(glued, Is.Empty, "deux-points à la française en dur : T(\" : \") ou T(\"{0} : \", …)");
        }

        // <summary>
        // A word that is invariable in French ("VM", "VM en marche") agreed with the same key twice stays singular in English ("Migrate the
        // 6 VM"): the plural takes a context ("VM@@pluriel").
        // </summary>
        void WordsN_WhenTheFrenchWordIsInvariable_ShouldGiveEnglishItsOwnPlural()
        {
            var root = RepositoryRoot();
            var same = Files(root, "Wilco.Web", "*.razor").Concat(Files(root, "Wilco.Web", "*.cs")).Concat(Files(root, "Entities", "*.cs"))
                .SelectMany(f => File.ReadAllLines(f).Select((line, i) => (File: f, Line: i + 1, Text: line)))
                .Where(l => SamePlural().IsMatch(l.Text))
                .Select(l => $"{Path.GetRelativePath(root, l.File)}:{l.Line} : {l.Text.Trim()}")
                .ToList();

            Assert.That(same, Is.Empty);
        }

        // <summary>Translated attribute written without @ or quotes (aria-label=T("Tâches")): Razor displays it as is, aria-label="@T("Tâches")".</summary>
        void RazorAttributes_WhenTranslated_ShouldUseTheAtSign()
        {
            var root = RepositoryRoot();
            var bare = ComponentFiles(root)
                .SelectMany(f => File.ReadAllLines(f).Select((line, i) => (File: f, Line: i + 1, Text: line)))
                .Where(l => !IsComment(l.Text) && BareTAttribute().IsMatch(l.Text))
                .Select(l => $"{Path.GetRelativePath(root, l.File)}:{l.Line} : {l.Text.Trim()}")
                .ToList();

            Assert.That(bare, Is.Empty, "attribut=T(…) sans @ : attribut=\"@T(…)\"");
        }

        // <summary>The "sur" of "288 Go sur 1 To" hard-coded in the interface (break, join): T(" sur "), "of" in English.</summary>
        void SurSeparator_WhenWrittenInTheInterface_ShouldPassThroughT()
        {
            var root = RepositoryRoot();
            var glued = Files(root, "Wilco.Web", "*.razor").Concat(Files(root, "Wilco.Web", "*.cs"))
                .SelectMany(f => File.ReadAllLines(f).Select((line, i) => (File: f, Line: i + 1, Text: line)))
                .Where(l => !IsComment(l.Text) && BareSur().IsMatch(l.Text))
                .Select(l => $"{Path.GetRelativePath(root, l.File)}:{l.Line} : {l.Text.Trim()}")
                .ToList();

            Assert.That(glued, Is.Empty, "« sur » en dur : T(\" sur \")");
        }

        void ErrorInLanguage_WhenTheReasonHasTwoValues_ShouldKeepBothInEnglish()
        {
            string french;
            using (new CultureScope(Languages.FrenchCulture))
                french = string.Format(CultureInfo.CurrentCulture, Messages.Software_ScriptOutdated, "pve-node-02", 21);
            using var _ = new CultureScope(Languages.EnglishCulture);

            Assert.That(GuestServiceRules.ErrorInLanguage(french),
                Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.Software_ScriptOutdated, "pve-node-02", "21")).And.Not.EqualTo(french));
        }

        // <summary>
        // The sentences of <c>HealthSolutionRules.Explanation</c> go through T in the "Set up" dialog (HealthFixDialog), but the test
        // above does not see them (literals of an array, not T calls): each has its translation.
        // </summary>
        void English_WhenAHealthExplanationIsShown_ShouldHaveATranslation()
        {
            var checks = typeof(HealthCheckIds).GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
                .Where(f => f.IsLiteral && f.FieldType == typeof(string)).Select(f => (string)f.GetRawConstantValue()!).Append("ceph.pg_degraded");
            var missing = checks.SelectMany(c => HealthSolutionRules.Explanation(c) ?? [])
                .Where(line => FrenchMark().IsMatch(Text.WithoutContext(line)) && !Text.English.ContainsKey(line)).Distinct().ToList();

            Assert.That(missing, Is.Empty, "phrase d'Explanation sans traduction : à ajouter dans Entities/Resources/Ui/en/sante.json");
        }

        // <summary>The "Set up the mail" button stayed in French in the English Health; each solution button and its tooltip have their translation.</summary>
        void English_WhenAHealthSolutionButtonIsShown_ShouldHaveItsLabelAndHintTranslated()
        {
            var solutions = typeof(HealthSolutionRules).GetFields(BindingFlags.Public | BindingFlags.Static)
                .Where(f => f.FieldType == typeof(HealthSolution)).Select(f => (HealthSolution)f.GetValue(null)!).ToList();
            var missing = solutions.SelectMany(x => new[] { x.Label, x.Hint })
                .Where(line => FrenchMark().IsMatch(Text.WithoutContext(line)) && !Text.English.ContainsKey(line)).Distinct().ToList();

            Assert.Multiple(() =>
            {
                Assert.That(solutions, Is.Not.Empty);
                Assert.That(missing, Is.Empty, "libellé ou infobulle d'un bouton de la Santé sans traduction : à ajouter dans Entities/Resources/Ui/en/sante.json");
            });
        }

        // <summary>The reason of an unreadable node (old script…) is kept for one hour then read back in each person's language, without repeating the node name.</summary>
        void DiskEncryptionError_WhenReadInEachLanguage_ShouldFollowTheReader()
        {
            var sed = new NodeDiskSedDto { Node = "pve-demo1", ErrorText = LocalText.Format(() => Messages.NodeSsh_ScriptOutdated, "pve-demo1", 67, 69) };
            string french, english;
            using (new CultureScope(Languages.FrenchCulture))
                french = sed.Error!;
            using (new CultureScope(Languages.EnglishCulture))
                english = sed.Error!;

            Assert.Multiple(() =>
            {
                Assert.That(french, Does.Contain("script en version 67"));
                Assert.That(english, Does.Not.Contain("script en version").And.Contain("67"));
                Assert.That(DiskSedRules.WithoutNodePrefix(french, "pve-demo1"), Does.StartWith("script en version 67"), "le nom du nœud n'est écrit qu'une fois");
                Assert.That(DiskSedRules.WithoutNodePrefix(english, "pve-demo1"), Does.Not.StartWith("pve-demo1"));
                Assert.That(DiskSedRules.WithoutNodePrefix("Aucune clé SSH", "pve-demo1"), Is.EqualTo("Aucune clé SSH"));
            });
        }

        void ErrorInLanguage_WhenTheMaintenanceKeyIsMissing_ShouldGiveTheReasonInEnglish()
        {
            string french;
            using (new CultureScope(Languages.FrenchCulture))
                french = Messages.NodeSsh_NoKey;
            using var _ = new CultureScope(Languages.EnglishCulture);

            Assert.That(GuestServiceRules.ErrorInLanguage(french), Is.EqualTo(Messages.NodeSsh_NoKey).And.Not.EqualTo(french));
        }

        // <summary>"node: reason" reasons of the API (tool preview, refusal of a move, threshold of a notification): colon of the language.</summary>
        void WordsLabeled_WhenAReasonNamesItsObject_ShouldUseTheColonOfTheLanguage(string culture, string expected)
        {
            using var _ = new CultureScope(CultureInfo.GetCultureInfo(culture));

            Assert.That(Words.Labeled("pve-node-02", "RAM"), Is.EqualTo(expected));
        }

        // <summary>Lists of reasons ("a ; b"): semicolon of the language, "a; b" in English.</summary>
        void WordsSemicolon_WhenReasonsAreJoined_ShouldUseTheSemicolonOfTheLanguage(string culture, string expected)
        {
            using var _ = new CultureScope(CultureInfo.GetCultureInfo(culture));

            Assert.That(string.Join(Words.Semicolon, "RAM", "disque local"), Is.EqualTo(expected));
        }

        void CsvExport_WhenABooleanIsExported_ShouldWriteItInTheLanguage(string culture, string expected)
        {
            using var _ = new CultureScope(CultureInfo.GetCultureInfo(culture));

            Assert.That(CsvExport.Format(true), Is.EqualTo(expected));
        }

        void WordsOf_WhenZeroInEnglish_ShouldUseThePlural()
        {
            using var _ = new CultureScope(Languages.EnglishCulture);

            Assert.That(Words.Of(0, Text.T("groupe"), Text.T("groupes")), Is.EqualTo("groups"));
        }
    }

    private static string? Render(string language, string key, object[] values) =>
        LanguageScope.Render(language, () =>
        {
            try
            {
                return string.Format(CultureInfo.CurrentCulture, Messages.ResourceManager.GetString(key, CultureInfo.CurrentUICulture)!, values);
            }
            catch (FormatException)
            {
                return null;
            }
        });

    /// <summary>Code lines of a component, excluding comments ("//", "@* … *@" on one or several lines).</summary>
    private static IEnumerable<(int Line, string Text)> MarkupLines(string file)
    {
        var inBlock = false;
        foreach (var (text, i) in File.ReadAllLines(file).Select((t, i) => (t, i)))
        {
            var code = inBlock ? "" : text;
            if (inBlock && text.Contains("*@", StringComparison.Ordinal))
            {
                inBlock = false;
                code = text[(text.IndexOf("*@", StringComparison.Ordinal) + 2)..];
            }
            else if (!inBlock && code.Contains("@*", StringComparison.Ordinal) && !code.Contains("*@", StringComparison.Ordinal))
            {
                inBlock = true;
                code = code[..code.IndexOf("@*", StringComparison.Ordinal)];
            }

            if (!IsComment(code))
                yield return (i + 1, BlockComment().Replace(code, " "));
        }
    }

    /// <summary>Words of translated texts that appear in no translation ("Masquer", "inconnu").</summary>
    private static HashSet<string> FrenchOnlyWords()
    {
        var english = Text.English.Values.SelectMany(v => Letters().Matches(v)).Select(m => m.Value.ToLowerInvariant()).ToHashSet(StringComparer.Ordinal);
        return Text.English.Keys.SelectMany(k => Letters().Matches(Text.WithoutContext(k))).Select(m => m.Value.ToLowerInvariant())
            .Where(w => w.Length > 2 && !english.Contains(w))
            .ToHashSet(StringComparer.Ordinal);
    }

    private static bool IsComment(string line) =>
        line.TrimStart() is var t && (t.StartsWith("//", StringComparison.Ordinal) || t.StartsWith('*') || t.StartsWith("@*", StringComparison.Ordinal));

    /// <summary>Components: the markup (.razor) and its code-behind (.razor.cs), where displayed texts also live.</summary>
    private static IEnumerable<string> ComponentFiles(string root) =>
        Files(root, "Wilco.Web", "*.razor").Concat(Files(root, "Wilco.Web", "*.razor.cs"));

    private static IEnumerable<string> Files(string root, string folder, string pattern) =>
        Directory.GetFiles(Path.Combine(root, folder), pattern, SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal));

    [GeneratedRegex("""(?<![\w.])(?:Text\.)?T\(\s*"(?<text>(?:[^"\\]|\\.)*)"[,)]""")]
    private static partial Regex TCall();

    [GeneratedRegex("""\b(?:Label|AllLabel|AriaLabel|Placeholder)="(?<text>[^"@][^"]*)"(?=[\s/>])""")]
    private static partial Regex ComponentText();

    [GeneratedRegex(@"[éèêàâçùûôîœÉÈÀÇ]|\b(?:de|du|des|les|une|pour|avec|sans|aucun|aucune|est|sont|dans|sur|par|publique|privée|voir|retirer|ajouter|modifier|supprimer|autres?|compte|externe|devient|migrer|derniers|panne|vers|depuis|tous|toutes|ouvrir|exemple|et|la|le|un|abord|copier|enregistrer|choisissez|injoignables?|lents?|lus?|carte|jeton)\b", RegexOptions.IgnoreCase)]
    private static partial Regex FrenchMark();

    [GeneratedRegex("""(?:Label|Unit|Noun)="@\(\s*[\w.]+ > 1 \? T\(|<span>@\(\s*[\w.]+ > 1 \? T\(|@\w+ @\(\s*\w+ > 1 \? T\(""")]
    private static partial Regex ManualCountLabel();

    [GeneratedRegex(@"(</strong>|</b>|@[\w.]+) : (@|<)")]
    private static partial Regex FrenchColon();

    [GeneratedRegex(""""\$?"[^"]*([éèêàç]|\bsur |\breste |utilisés)[^"]*"""")]
    private static partial Regex HardCodedFrench();

    [GeneratedRegex(@"« (?<label>\p{Lu}[^»]*?) »")]
    private static partial Regex QuotedLabel();

    [GeneratedRegex("_Job|_Step|_Phase")]
    private static partial Regex JobTextKey();

    [GeneratedRegex(@"Words\.(N|Of)\([^;]*?T\(""(?<w>[^""]+)""\), T\(""\k<w>""\)\)")]
    private static partial Regex SamePlural();

    [GeneratedRegex(@"[^\W\d_]+")]
    private static partial Regex Letters();

    [GeneratedRegex(""""\$"(?<body>(?:[^"{\\]|\\.|\{\{|\{(?:[^{}]|\{[^{}]*\})*\})*)"""")]
    private static partial Regex Interpolation();

    [GeneratedRegex(@"\{(?:[^{}]|\{[^{}]*\})*\}")]
    private static partial Regex Hole();

    [GeneratedRegex(@"(?<![\w\-=./<])[^\W\d_]+(?![\w\-=./>])")]
    private static partial Regex LooseWord();

    [GeneratedRegex(""""(?:\?\??|:|=>)\s*"(?<text>(?:[^"\\]|\\.)*)(?=")"""")]
    private static partial Regex ChoiceOperand();

    /// <summary>Sort key of a table ("Nom_2", "RAM max (octets)_11"): never displayed.</summary>
    [GeneratedRegex(@"_\d+$")]
    private static partial Regex SortKey();

    [GeneratedRegex(@"@\*.*?\*@")]
    private static partial Regex BlockComment();

    [GeneratedRegex("""\s[\w-]+=T\(""")]
    private static partial Regex BareTAttribute();

    [GeneratedRegex(@"\b(and|the|of|is|are|with)\b")]
    private static partial Regex EnglishStopWord();

    [GeneratedRegex(""""(?<!T\()" sur """")]
    private static partial Regex BareSur();
}
