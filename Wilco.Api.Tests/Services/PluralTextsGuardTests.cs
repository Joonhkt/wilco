using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Rule: a text agrees with the number (<c>Words.N</c>, <c>Words.Of</c>, <c>Words.Format</c>), never "word(s)".
///     Texts still written with "(s)" are listed here, to be made to agree by their area: the list can only
///     get shorter, any new "(s)" makes the guard fail.
/// </summary>
[TestFixture]
public sealed partial class PluralTextsGuardTests
{
    /// <summary>Screen texts (<c>T("…")</c>) still with "(s)", per Wilco.Web file.</summary>
    private static readonly HashSet<string> _KnownScreenTexts = new(StringComparer.Ordinal)
    {
        "Réseau des nœuds · {0} changement(s)",
        "il y a {0} an(s)",
        "de « {0} » : {1} y sauvegarde(nt) aussi un",
        ": {0} à chaud, {1} en attente de redémarrage. {2} refusée(s), {3} en échec.",
        "{0} rôle(s) repris de {1}",
        "Retirer {0} affectation(s) ?"
    };

    /// <summary>Messages.resx keys still with "(s)".</summary>
    private static readonly HashSet<string> _KnownResxKeys = new(StringComparer.Ordinal)
    {
        "Error_Labo_DeleteIncomplete", "Jobs_Notify_InterruptedBody", "GuestDelete_EarlierBackups", "GuestDelete_UnknownBackups",
        "GuestDelete_EarlierFileBackups", "GuestDelete_UnknownFileBackups", "Pbs_Delete_Protected", "Maintenance_HaLeft_ToHa", "Services_Ports",
        "Services_DockerSummary", "Sdn_Checked", "Sdn_Node_Done", "CephOsdBatch_Title", "Packages_Win_DoneRebooted", "Packages_Win_KbFailedMore",
        "Packages_Win_WingetDone", "Clone_Step_Keys", "AuditText_Dashboard_Saved", "AuditText_Dashboard_SavedDropped", "AuditText_Wall_Created",
        "AuditText_Wall_Saved", "AuditText_Wall_Renamed", "AuditText_Labo_Settings", "AuditText_Labo_TemplateRemoved",
        "AuditText_Labo_GuacamoleRemoved", "AuditText_Client_DeployAbandoned", "AuditText_Firmware_Reset", "CephAlerts_Audit",
        "ActionPlanner_Step_Done", "Configuration_Warning_UsersMatched", "GuestCommand_Audit_Lines", "NetworkAlign_Checked", "NicPinVerify_Renamed",
        "NicPinVerify_Sdn", "NicPinVerify_Ifd", "Connector_Test_Gatus", "Gatus_Audit_ConfigWritten", "Health_WebCertificate_Expiring_Detail",
        "Probe_Audit_Migrated", "CephFix_Cause_FreeDisks", "Sante_Fix_Quorum_Cause", "Docker_Step_SnapshotDone", "Docker_Step_KeepDone",
        "Docker_Audit_Revert", "Sante_Fix_Snapshots_Cause", "Sante_Fix_Repos_Cause", "Sante_Fix_Repos_Target", "Health_TasksStopped",
        "Identities_Error_PurgeFailed", "AuditText_Partner_Classes", "AuditText_Partner_Attach", "AuditText_EntraAppDisconnectedPeople"
    };

    [GeneratedRegex(@"\bT\(\s*""((?:[^""\\]|\\.)*)""")]
    private static partial Regex ScreenText();

    [GeneratedRegex(@"\p{L}\((s|es|e|x|nt)\)")]
    private static partial Regex OptionalPlural();

    [Test]
    public void ScreenTexts_WhenTheyCount_ShouldAgreeWithTheNumberNotWriteAnOptionalPlural()
    {
        var web = Path.Combine(RepositoryRoot(), "Wilco.Web");
        var separator = Path.DirectorySeparatorChar;
        var faults = Directory.EnumerateFiles(web, "*.razor", SearchOption.AllDirectories)
            .Concat(Directory.EnumerateFiles(web, "*.cs", SearchOption.AllDirectories))
            .Where(f => !f.Contains($"{separator}obj{separator}", StringComparison.Ordinal) && !f.Contains($"{separator}bin{separator}", StringComparison.Ordinal))
            .SelectMany(f => ScreenText().Matches(File.ReadAllText(f))
                .Select(m => m.Groups[1].Value)
                .Where(text => HasOptionalPlural(text) && !_KnownScreenTexts.Contains(text))
                .Select(text => $"{Path.GetRelativePath(web, f).Replace('\\', '/')} : {text}"))
            .ToList();

        Assert.That(faults, Is.Empty, "texte à accorder par Words.N, Words.Of ou Words.Format (deux textes, singulier et pluriel)");
    }

    [Test]
    public void Messages_WhenTheyCount_ShouldAgreeWithTheNumberNotWriteAnOptionalPlural()
    {
        var resx = XDocument.Load(Path.Combine(RepositoryRoot(), "Entities", "Resources", "Messages.resx"));
        var faults = resx.Root!.Elements("data")
            .Where(d => HasOptionalPlural(d.Element("value")?.Value ?? "") && !_KnownResxKeys.Contains(d.Attribute("name")!.Value))
            .Select(d => d.Attribute("name")!.Value)
            .ToList();

        Assert.That(faults, Is.Empty, "message à accorder : une paire _One / _Many lue par Words.Format");
    }

    [TestCase("{0} jeton(s) expiré(s)", true)]
    [TestCase("{0} y sauvegarde(nt) aussi", true)]
    [TestCase("{0} jetons expirés", false)]
    [TestCase("Adresse http(s) attendue.", false)]
    [TestCase("Contrôle toutes les (s)", false)]
    public void HasOptionalPlural_WhenATextIsRead_ShouldSpotOnlyAWordWithAnOptionalEnding(string text, bool expected) =>
        Assert.That(HasOptionalPlural(text), Is.EqualTo(expected));

    private static bool HasOptionalPlural(string text) => OptionalPlural().IsMatch(text.Replace("http(s)", "", StringComparison.Ordinal));
}
