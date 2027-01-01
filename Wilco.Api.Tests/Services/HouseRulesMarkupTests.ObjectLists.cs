using System.Text.RegularExpressions;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     A list of objects for a same action, everywhere: the sentence ends with ":", then one object per line (<c>ObjectList</c> on the text
///     side, <c>ObjectLines</c> component on screen).
/// </summary>
public sealed partial class HouseRulesMarkupTests
{
    /// <summary>
    ///     Health sentences that keep an inline list, with the reason: they are not objects targeted by the action, or the text is a
    ///     title, a job step or an audit detail (one line).
    /// </summary>
    private static readonly Dictionary<string, string> InlineHealthLists = new(StringComparer.Ordinal)
    {
        ["Sante_Fix_TwoNodes_Step2"] = "titre d'une étape de job, une ligne",
        ["Health_FleecingGap"] = "titre d'un point ; les hôtes sont dans la liste dessous",
        ["Sante_Fix_AddNode_Audit"] = "détail d'audit (valeur technique)",
        ["Sante_Fix_Corosync_Audit"] = "détail d'audit (valeur technique)",
        ["Sante_Fix_Zones_CauseTie"] = "fuseaux à égalité : des valeurs, pas des objets (les nœuds sont un par ligne)",
        ["Hosts_Health_InterfacesMissing"] = "note d'une pastille d'un seul nœud",
        ["Hosts_Health_CorosyncMissingLink"] = "titre d'un point (numéros de lien)",
        ["Ceph_Health_Flags"] = "drapeaux Ceph : des valeurs, pas des objets",
        ["Sante_Ui_NothingToReport"] = "comptes par gravité, des valeurs",
        ["Sante_Fix_HaPutBack_Cause"] = "options de la ressource HA (clé=valeur), des valeurs"
    };

    /// <summary>
    ///     Sentences outside Health that keep an inline list of values (actions, flags, versions, ports, mail text, title, label), with the
    ///     reason: they are not objects targeted by the action. Any other sentence that joins with commas makes the test fail.
    /// </summary>
    private static readonly Dictionary<string, string> InlineLists = new(StringComparer.Ordinal)
    {
        ["AppTemplate_Audit_Detail"] = "détail d'audit d'un modèle d'application : paramètres et « qui » d'une révision, sur une ligne de l'audit (avant → après)",
        ["CephClean_Signal_Osd"] = "OSD au-delà du seuil avec leur %, une pastille d'une ligne de la fenêtre Faire de la place",
        ["CephClean_Signal_Pool"] = "pools au-delà du seuil avec leur %, une pastille d'une ligne de la fenêtre Faire de la place",
        ["CephSpread_Shared"] = "buckets CRUSH d'un site entre parenthèses, exemple de PO",
        ["N3_Local_Disk"] = "stockages du disque local : l'emplacement, une valeur dans un groupe nominal",
        ["Sante_N1_NotAbsorbedGuests"] = "fin du résumé d'une ligne du calcul N+1 (VM et tailles)",
        ["GuestFirewall_OwnVm"] = "ports, des valeurs",
        ["Onboard_DnsOk"] = "serveurs DNS, des valeurs",
        ["AuditText_Http_Roles"] = "rôles, des valeurs",
        ["Dashboard_Error_UnknownRole"] = "rôles possibles, des valeurs",
        ["Error_Labo_ExtensionDays"] = "durées proposées, des valeurs",
        ["Roles_Scope_Guest"] = "numéros de VM d'une portée de droit, des valeurs",
        ["Integration_Disabled_NoItRecipients"] = "adresses des destinataires enregistrées dans la notification, des valeurs",
        ["Error_Connector_GuacamoleDataSource"] = "sources de données du connecteur, des valeurs",
        ["Mandate_Sentence"] = "gestes du mandat, des actions",
        ["Ai_Fix_GuideLink"] = "consigne à l'IA, noms d'écrans",
        ["Docker_AddressUnknown"] = "adresses lues, des valeurs",
        ["Dashboard_NotCountedOne"] = "note d'une carte, une ligne",
        ["Mcp_Facts_HaRule"] = "texte pour l'IA (MCP)",
        ["Mcp_Facts_Ha"] = "texte pour l'IA (MCP)",
        ["Words_Other"] = "liste grammaticale avec « et »",
        ["AuditText_Passkey_Signed"] = "gestes signés, des actions",
        ["Notif_Mandate_GivenBody"] = "gestes du mandat, des actions",
        ["Notif_Mandate_EndingBody"] = "gestes du mandat, des actions",
        ["Maintenance_Step_SnapshotDelete"] = "titre d'étape de job, une ligne",
        ["AuditText_Labo_ItRequest"] = "canaux et statuts, une ligne",
        ["Corosync_NoCopy"] = "copies notées, des valeurs",
        ["Firewall_GroupUsers_Nodes"] = "fragment d'un résumé d'usage",
        ["AuditText_None"] = "flags Ceph, des valeurs",
        ["ClusterPower_CephResumed"] = "flags Ceph, des valeurs",
        ["CephPause_AlreadyPaused"] = "flags Ceph, des valeurs",
        ["CephOsdBatch_Paused"] = "flags Ceph, des valeurs",
        ["CephOsd_RecoveryFlags"] = "flags Ceph, des valeurs",
        ["AuditText_Labo_CreatedSize"] = "détail d'audit composé en une ligne",
        ["AuditText_Labo_CreatedIps"] = "détail d'audit composé en une ligne",
        ["Task_IoLimit"] = "clés de réglage, des valeurs",
        ["Ui_CloudInit_RegenerateMessage"] = "réglages cloud-init, des valeurs",
        ["Ui_Config_Restart"] = "réglages de la VM, des valeurs",
        ["Explain_Functions_Many"] = "libellés de fonctions",
        ["Explain_Never_Datacenters"] = "explication des droits, pas d'action",
        ["Pbs_Match_Unread"] = "note d'une ligne de tableau",
        ["Command_Search_Hint_Default"] = "aide de la recherche",
        ["Docker_AddressNone"] = "adresses lues, des valeurs",
        ["AuditText_Configuration_Export"] = "parties exportées, des valeurs",
        ["CephFix_Title_Redundancy"] = "titre d'un point de Santé",
        ["Onboard_ClockChange"] = "serveurs NTP, des valeurs",
        ["PbsSync_Rights"] = "droits du jeton, des valeurs",
        ["CephAlerts_AuditMute"] = "codes d'alerte, des valeurs",
        ["Theme_Check_Backgrounds"] = "ligne d'un contrôle de thème",
        ["Theme_Check_MissingMany"] = "ligne d'un contrôle de thème",
        ["Theme_Check_Invalid"] = "ligne d'un contrôle de thème",
        ["NodeTuning_GovernorUnavailable"] = "gouverneurs, des valeurs",
        ["ClientChecks_Window_And"] = "liste grammaticale avec « et »",
        ["Network_And"] = "liste grammaticale avec « et »",
        ["List_And"] = "liste grammaticale avec « et »",
        ["Words_Others"] = "liste grammaticale avec « et »",
        ["Connectivity_VersionMismatch"] = "versions, des valeurs",
        ["Network_Flow_Nodes"] = "résumé d'un flux, une ligne",
        ["Network_Search_ExitOf"] = "résultat de recherche, une ligne",
        ["Rapport_Objet_RienASignaler"] = "objet de mail, une ligne",
        ["BackupMail_NoGuest"] = "texte de mail, une ligne",
        ["Dashboard_NotCounted"] = "note d'une carte, une ligne",
        ["Vuln_Hint_Service"] = "ports, des valeurs",
        ["Pbs_Access_PrivilegeOn"] = "résumé de droits PBS",
        ["Maintenance_Title"] = "titre, des actions",
        ["Maintenance_Ceph_Warnings"] = "codes d'alerte Ceph, des valeurs",
        ["StoragePurge_Keep"] = "réglages de rétention, des valeurs",
        ["Sante_LateReason_Schedule"] = "raison courte d'un tableau",
        ["Sante_LateReason_Disabled"] = "raison courte d'un tableau",
        ["Audit_LogsRead_Title"] = "résumé de lecture, des valeurs",
        ["Packages_Cause_Eol"] = "familles de dépôts, des valeurs",
        ["Packages_Cause_Vault"] = "familles de dépôts, des valeurs",
        ["NodeSshScript_Since"] = "libellés de fonctions",
        ["NodeSshScript_NoKey"] = "libellés de fonctions",
        ["Ai_Fix_GuideAction"] = "consigne à l'IA, des gestes",
        ["Backup_Schedule_Days"] = "jours, des valeurs",
        ["PendingConfig_BootNone"] = "périphériques de démarrage, des valeurs",
        ["Services_Databases"] = "nom d'un service, une ligne",
        ["ClientCatalogMap_EditWithParameters"] = "libellé de bouton, une ligne"
    };

    /// <summary>
    ///     Remaining calls to <c>Words.List</c> ("a, b and c"), per file (number of calls), with the reason: the list is a value or a
    ///     noun phrase in a one-line sentence (title, badge, button, audit text, toast), not objects targeted by the action.
    /// </summary>
    private static readonly Dictionary<string, (int Calls, string Reason)> InlineWordsLists = new(StringComparer.Ordinal)
    {
        ["MaintenanceWizardStepRules.cs"] = (1, "noms de VM dans le titre d'une étape de job, une ligne"),
        ["ObjectGroupViewRules.cs"] = (1, "porteurs d'un droit dans une phrase d'une ligne (« Perdront … »)"),
        ["SdnRules.cs"] = (3, "sous-réseaux qui se chevauchent ou déjà pris par un nœud : des valeurs dans un message de champ"),
        ["GrantAssistantRules.cs"] = (2, "résumé d'une ligne d'une demande de droit"),
        ["OperationTargetCard.razor"] = (1, "datacenters en lecture seule : pastille d'une ligne"),
        ["SdnNewVnetDialog.razor"] = (2, "VNets déjà posés et sources d'une proposition : valeurs dans une note d'une ligne"),
        ["ObjectGroupDeleteDialog.razor"] = (2, "groupes parents dans une phrase et un bouton d'une ligne"),
        ["LinkedGroupChangeTexts.cs"] = (1, "rôles et lieux d'une personne : valeurs dans une phrase d'une ligne")
    };

    [GeneratedRegex(@"string\.Join\(\s*"", """)]
    private static partial Regex CommaJoin();

    [GeneratedRegex(@"Words\.List\(")]
    private static partial Regex WordsListCall();

    [GeneratedRegex(@"string\.Join\(\s*"", "",\s*")]
    private static partial Regex BareCommaJoin();

    private static IEnumerable<string> SourceFiles(string root, params string[] dirs) =>
        dirs.SelectMany(d => Directory.EnumerateFiles(Path.Combine(root, d), "*.*", SearchOption.AllDirectories))
            .Where(f => (f.EndsWith(".cs", StringComparison.Ordinal) || f.EndsWith(".razor", StringComparison.Ordinal))
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal));

    [GeneratedRegex(@"Messages\.(?<key>\w+)")]
    private static partial Regex MessageKey();

    /// <summary>
    ///     Comma-joined sentences of a file: each <c>string.Join(", ", …)</c> (on one or several lines) is attached to the call
    ///     that wraps it and names a resx sentence (<c>F(Messages.X, …)</c>, <c>AuditDetail.Of(nameof(Messages.X), …)</c>), the keys of that call.
    /// </summary>
    private static IEnumerable<(string File, IReadOnlyList<string> Keys)> JoinedSentences(string path)
    {
        var name = Path.GetFileName(path);
        var text = File.ReadAllText(path);
        foreach (Match join in CommaJoin().Matches(text))
        {
            var keys = EnclosingKeys(text, join.Index);
            if (keys.Count == 0)
                keys = LineKeys(text, join.Index);
            if (keys.Count > 0)
                yield return (name, keys);
        }
    }

    /// <summary>Resx keys written on the <c>string.Join</c> line (list appended to a sentence outside a call:
    /// <c>Messages.X + string.Join(…)</c>).</summary>
    private static List<string> LineKeys(string text, int at)
    {
        var start = text.LastIndexOf('\n', at) + 1;
        var end = text.IndexOf('\n', at);
        return [.. MessageKey().Matches(text[start..(end < 0 ? text.Length : end)]).Select(m => m.Groups["key"].Value).Distinct()];
    }

    /// <summary>Resx keys of the closest call around <paramref name="at" /> that names some (up to the start of the statement or
    /// block).</summary>
    private static List<string> EnclosingKeys(string text, int at)
    {
        var depth = 0;
        for (var i = at - 1; i >= 0 && at - i < 3000; i--)
        {
            switch (text[i])
            {
                case ';' or '{' when depth == 0 && (text[i] == ';' || text[i + 1] is '\r' or '\n'):
                    return [];
                case ')':
                    depth++;
                    break;
                case '(' when depth > 0:
                    depth--;
                    break;
                case '(':
                    var close = i + 1;
                    for (var level = 1; close < text.Length && level > 0; close++)
                        level += text[close] == '(' ? 1 : text[close] == ')' ? -1 : 0;
                    var keys = MessageKey().Matches(text.Substring(i, close - i)).Select(m => m.Groups["key"].Value).Distinct().ToList();
                    if (keys.Count > 0)
                        return keys;
                    break;
            }
        }

        return [];
    }

    [GeneratedRegex(@" :\{\d+\}(?!$|&#10;)")]
    private static partial Regex ListNotLast();

    [Test]
    public void ObjectLists_WhenScanned_ShouldPutOneObjectPerLine()
    {
        var root = RepositoryRoot();
        var healthJoins = new[] { Path.Combine("Wilco.Api", "Services"), Path.Combine("Entities", "Services") }
            .SelectMany(d => Directory.EnumerateFiles(Path.Combine(root, d), "Health*.cs"))
            .SelectMany(JoinedSentences)
            .ToList();
        var health = healthJoins
            .Where(x => !x.Keys.Any(InlineHealthLists.ContainsKey))
            .Select(x => $"{x.File} : {x.Keys[0]}")
            .ToList();

        var otherJoins = new[] { "Wilco.Api", "Wilco.Web", Path.Combine("Entities", "Services") }
            .SelectMany(d => Directory.EnumerateFiles(Path.Combine(root, d), "*.*", SearchOption.AllDirectories))
            .Where(f => (f.EndsWith(".cs", StringComparison.Ordinal) || f.EndsWith(".razor", StringComparison.Ordinal))
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains("Mcp", StringComparison.Ordinal) && !Path.GetFileName(f).StartsWith("Health", StringComparison.Ordinal))
            .SelectMany(JoinedSentences)
            .ToList();
        var left = otherJoins
            .Where(x => !x.Keys.Any(InlineLists.ContainsKey))
            .Select(x => $"{x.File} : {x.Keys[0]}")
            .ToList();

        // An entry that is no longer used (sentence converted or removed) leaves the list: each kept entry has its reason and its sentence.
        var stale = InlineLists.Keys.Where(k => !otherJoins.Any(j => j.Keys.Contains(k)))
            .Concat(InlineHealthLists.Keys.Where(k => !healthJoins.Any(j => j.Keys.Contains(k))))
            .ToList();

        var resx = File.ReadAllText(Path.Combine(root, "Entities", "Resources", "Messages.resx"));
        var notLast = Regex.Matches(resx, @"<data name=""(?<key>[^""]+)""[^>]*>\s*<value>(?<value>.*?)</value>", RegexOptions.Singleline)
            .Where(m => ListNotLast().IsMatch(m.Groups["value"].Value))
            .Select(m => m.Groups["key"].Value)
            .ToList();

        // Screens (Wilco.Web): no bare string.Join(", ") left. Objects: ObjectList.Below (sentence "…: {0}" in ObjectLines) or
        // ObjectList.Lines (tooltip); values (ports, rights, versions, columns, CSV): ObjectList.Values.
        var rawJoins = SourceFiles(root, "Wilco.Web")
            .SelectMany(file => File.ReadAllLines(file).Select((line, i) => (file, line, n: i + 1)))
            .Where(x => BareCommaJoin().IsMatch(x.line) && !x.line.Contains("Messages.", StringComparison.Ordinal))
            .Select(x => $"{Path.GetFileName(x.file)}:{x.n}")
            .ToList();

        var wordsCalls = SourceFiles(root, "Wilco.Web", "Wilco.Api", Path.Combine("Entities", "Services"))
            .Select(file => (Name: Path.GetFileName(file), Calls: WordsListCall().Count(File.ReadAllText(file))))
            .Where(x => x.Calls > 0 && x.Name != "Words.cs")
            .ToDictionary(x => x.Name, x => x.Calls);
        var wordsLeft = wordsCalls.Where(x => !InlineWordsLists.TryGetValue(x.Key, out var allowed) || allowed.Calls != x.Value)
            .Select(x => $"{x.Key} : {x.Value} appel(s) de Words.List")
            .Concat(InlineWordsLists.Keys.Where(k => !wordsCalls.ContainsKey(k)).Select(k => $"{k} : entrée de InlineWordsLists sans appel"))
            .ToList();

        Assert.Multiple(() =>
        {
            Assert.That(rawJoins, Is.Empty, "écran : string.Join(\", \") nu ; des objets, ObjectList.Below / ObjectList.Lines (un par ligne), des valeurs, ObjectList.Values\n"
                                            + string.Join("\n", rawJoins));
            Assert.That(wordsLeft, Is.Empty, "Words.List (« a, b et c ») ne sert pas pour des objets d'une même action : ObjectList.Below, ou InlineWordsLists avec sa raison\n"
                                             + string.Join("\n", wordsLeft));
            Assert.That(health, Is.Empty, "Santé : liste d'objets jointe par des virgules dans une phrase : ObjectList.Block (phrase « … :{n} ») ou ObjectList.Lines\n"
                                          + string.Join("\n", health));
            Assert.That(left, Is.Empty, "phrase qui joint une liste d'objets par des virgules : ObjectList.Block, un objet par ligne, ou InlineLists avec sa raison\n"
                                        + string.Join("\n", left));
            Assert.That(stale, Is.Empty, "entrée de InlineLists ou InlineHealthLists qui ne correspond plus à aucune phrase jointe : la retirer\n" + string.Join("\n", stale));
            Assert.That(notLast, Is.Empty, "texte resx « … :{n} » : la liste d'objets vient en dernier, juste après « : » (ou suivie d'une autre liste sur la ligne suivante)\n" + string.Join("\n", notLast));
            Assert.That(File.Exists(Path.Combine(root, "Wilco.Web", "Shared", "Components", "ObjectLines.razor")), Is.True, "composant ObjectLines");
            Assert.That(Razor(Path.Combine(root, "Wilco.Web", "Pages", "Health", "HealthFixDialog.razor")), Does.Contain("<ObjectLines Text=\"@fix.Cause\""),
                "fenêtre de correction de la Santé : la cause par ObjectLines");
            Assert.That(Razor(Path.Combine(root, "Wilco.Web", "Shared", "Components", "Dialog", "OperationTargetCard.razor")),
                Does.Contain("<ObjectLines Text=\"@target.Scope\"").And.Contain("<ObjectLines Text=\"@detail\""), "carte de la cible : portée et détail par ObjectLines");
            Assert.That(File.ReadAllText(Path.Combine(root, "Wilco.Web", "Shared", "Components", "ToastContainer.razor.css")), Does.Contain("white-space: pre-line"),
                "toasts : un objet par ligne");
            // Object lists of Clients and Lab, one per line.
            string Page(params string[] path) => Razor(Path.Combine([root, "Wilco.Web", "Pages", .. path]));
            Assert.That(Page("Clients", "ClientCompose.razor"), Does.Contain("ObjectList.Lines(plan.Probes.Select(p => p.Name))"), "Composer : sondes du plan");
            Assert.That(Page("Clients", "ClientsRegistry.razor"), Does.Contain("ObjectList.Below(clients.Select(c => c.Code))"), "Registre : Semaphore en masse");
            Assert.That(Page("Clients", "ClientDeploy.razor"), Does.Contain("ObjectList.Below(plan.Vms.Select("), "Nouveau client : VM");
            Assert.That(Page("Clients", "PartnerAttachDialog.razor"), Does.Contain("ObjectList.Block(names)").And.Contain("T(\"{0} rattaché à {1}.\""),
                "Partenaire : client rattaché nommé");
            Assert.That(Page("Labo", "LaboNewDialog.razor"), Does.Contain("<ObjectLines Text=\"@refusal\""), "Labo : nœuds du refus de capacité");
            Assert.That(Page("Labo", "AccueilLabo.razor"), Does.Contain("<ObjectLines Text=\"@notice\"").And.Contain("<ObjectLines Text=\"@error\""));
            Assert.That(Page("Labo", "LaboEnvironment.razor"), Does.Contain("<ObjectLines Text=\"@notice\"").And.Contain("<ObjectLines Text=\"@error\""));
            // Tooltips and confirmation of Templates, all environments, one object per line.
            Assert.That(Page("Labo", "LaboTemplates.razor"), Does.Contain("ObjectList.Lines(row.Models.Select(m => m.Name))").And.Contain("ObjectList.Lines(toReview.Select(")
                .And.Contain("ObjectList.Below(names)"), "Templates : modèles, à vérifier, retrait");
            Assert.That(Page("Labo", "LaboAll.razor"), Does.Contain(": ObjectList.Lines(env.Vms.Select("), "Tous les environnements : VM de l'infobulle");
        });
    }
}
