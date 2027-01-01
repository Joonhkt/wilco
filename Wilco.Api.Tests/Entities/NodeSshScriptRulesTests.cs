using Entities.Resources;
using Entities.Services;
using static Entities.Localization.Text;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     SSH key script outside Integrations (pure core NodeSshScriptRules): what a version blocks, texts of a node's
///     page and of Health, shared dialog. Versions are always read from the application, never written here.
/// </summary>
[TestFixture]
public sealed class NodeSshScriptRulesTests
{
    private static readonly int _Target = NodeSshRules.ScriptVersion;

    /// <summary>Version preceding the last added function (27 only renames the script to wilco-maint): it is missing something.</summary>
    private static readonly int _Late = NodeSshScriptRules.Features.Max(f => f.Since) - 1;

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("RowVersionAndNote_ShouldFollowTheChosenFeatures", RowVersionAndNote_ShouldFollowTheChosenFeatures),
            ("Preselect_ShouldCheckWhatTheOpeningPlaceAsksFor", Preselect_ShouldCheckWhatTheOpeningPlaceAsksFor),
            ("Visible_ShouldKeepOnlyTheOpeningDatacenterExceptFromHealth", Visible_ShouldKeepOnlyTheOpeningDatacenterExceptFromHealth),
            ("BlockedText_WhenTwoVersionsBehind_ShouldNameEachFeatureWithItsVersion", BlockedText_WhenTwoVersionsBehind_ShouldNameEachFeatureWithItsVersion),
            ("Work_ShouldGreyOfflineReinstallAndUpToDateHosts", Work_ShouldGreyOfflineReinstallAndUpToDateHosts),
            ("GroupCountAndButton_ShouldCountHosts", GroupCountAndButton_ShouldCountHosts),
            ("Features_ShouldComeFromTheCommandsAndBeSortedNewestFirst", Features_ShouldComeFromTheCommandsAndBeSortedNewestFirst),
            ("HealthTitle_ShouldCountNodesAndNameTheBlockedFeatures", HealthTitle_ShouldCountNodesAndNameTheBlockedFeatures),
            ("NotInstalled_ShouldOnlyApplyToADatacenterWithoutAnyJoinedHost", NotInstalled_ShouldOnlyApplyToADatacenterWithoutAnyJoinedHost),
            ("Chip_ShouldOnlyShowForALateScript", Chip_ShouldOnlyShowForALateScript),
            ("Button_ShouldSayWhatWillReallyRun", Button_ShouldSayWhatWillReallyRun),
            ("ShowInstallCommand_ShouldFollowReinstallOrAnEmptyScopedDatacenter", ShowInstallCommand_ShouldFollowReinstallOrAnEmptyScopedDatacenter),
            ("Blocked_WhenTheTargetMoves_ShouldFollowItRatherThanAFixedNumber", Blocked_WhenTheTargetMoves_ShouldFollowItRatherThanAFixedNumber),
            ("Waiting_ShouldSayWhatIsBlockedUntilTheUpdate", Waiting_ShouldSayWhatIsBlockedUntilTheUpdate),
            ("BlockedText_WhenSeveralHosts_ShouldUseTheOldestVersion", BlockedText_WhenSeveralHosts_ShouldUseTheOldestVersion),
            ("Blocked_WhenTheScriptIsOneVersionBehind_ShouldListOnlyWhatTheTargetBrings", Blocked_WhenTheScriptIsOneVersionBehind_ShouldListOnlyWhatTheTargetBrings),
            ("Blocked_WhenUnknownCurrentOrNewer_ShouldBeEmpty (null)", () => Blocked_WhenUnknownCurrentOrNewer_ShouldBeEmpty(null)),
            ("Blocked_WhenUnknownCurrentOrNewer_ShouldBeEmpty (_Target)", () => Blocked_WhenUnknownCurrentOrNewer_ShouldBeEmpty(_Target)),
            ("Blocked_WhenUnknownCurrentOrNewer_ShouldBeEmpty (_Target + 1)", () => Blocked_WhenUnknownCurrentOrNewer_ShouldBeEmpty(_Target + 1)),
            ("BlockedText_WhenTheScriptMustBePastedAgain_ShouldSayEverythingButUpgrade", BlockedText_WhenTheScriptMustBePastedAgain_ShouldSayEverythingButUpgrade));

        void RowVersionAndNote_ShouldFollowTheChosenFeatures()
        {
            var late = _Late;

            Assert.Multiple(() =>
            {
                Assert.That(NodeSshScriptRules.RowVersion(SshScriptWork.Run, late, true), Is.EqualTo(NodeSshScriptRules.Transition(late)));
                Assert.That(NodeSshScriptRules.RowVersion(SshScriptWork.UpToDate, _Target, true), Is.EqualTo(F(Messages.NodeTuning_Script_Current, NodeScriptVersion.Text(_Target))));
                Assert.That(NodeSshScriptRules.RowVersion(SshScriptWork.Reinstall, 1, true), Is.EqualTo(F(Messages.NodeSshScript_Row_Reinstall, 1)));
                Assert.That(NodeSshScriptRules.RowVersion(SshScriptWork.Offline, late, true), Is.EqualTo(Messages.NodeSshScript_Row_Offline));
                Assert.That(NodeSshScriptRules.RowVersion(SshScriptWork.Run, late, false), Is.EqualTo(F(Messages.NodeSshScript_Version, NodeScriptVersion.Text(late))), "script pas coché");
                Assert.That(NodeSshScriptRules.RowNote(SshScriptWork.Run, late, false, true, false),
                    Is.EqualTo(F(Messages.NodeSshScript_Unlocks, NodeSshScriptRules.BlockedText(late, false))));
                Assert.That(NodeSshScriptRules.RowNote(SshScriptWork.Run, _Target, false, false, true), Is.Null, "le bandeau à retirer est dit dans les fonctions");
                Assert.That(NodeSshScriptRules.RowNote(SshScriptWork.UpToDate, _Target, true, false, true), Is.EqualTo(Messages.NodeSshScript_Row_NagDone));
                Assert.That(NodeSshScriptRules.RowNote(SshScriptWork.Reinstall, 1, false, true, false), Is.EqualTo(Messages.NodeSshScript_Row_ReinstallNote));
                Assert.That(NodeSshScriptRules.RowNote(SshScriptWork.Offline, late, false, true, true), Is.Null);
            });
        }

        void Preselect_ShouldCheckWhatTheOpeningPlaceAsksFor()
        {
            var late = _Late;

            Assert.Multiple(() =>
            {
                Assert.That(NodeSshScriptRules.Preselect(SshScriptOpening.Node, SshScriptWork.Run, late, true, true), Is.True);
                Assert.That(NodeSshScriptRules.Preselect(SshScriptOpening.Node, SshScriptWork.Run, late, true, false), Is.False, "un autre nœud");
                Assert.That(NodeSshScriptRules.Preselect(SshScriptOpening.Health, SshScriptWork.Run, late, false, false), Is.True, "tous les hôtes en retard");
                Assert.That(NodeSshScriptRules.Preselect(SshScriptOpening.Health, SshScriptWork.Run, null, false, false), Is.False, "version inconnue : pas en retard");
                Assert.That(NodeSshScriptRules.Preselect(SshScriptOpening.Datacenter, SshScriptWork.Run, late, false, false), Is.False, "autre datacenter");
                Assert.That(NodeSshScriptRules.Preselect(SshScriptOpening.Cluster, SshScriptWork.Run, null, true, false), Is.True, "tout le cluster");
                Assert.That(NodeSshScriptRules.Preselect(SshScriptOpening.Cluster, SshScriptWork.Reinstall, 1, true, false), Is.False, "jamais un grisé");
                Assert.That(NodeSshScriptRules.Preselect(SshScriptOpening.Health, SshScriptWork.Run, _Target, false, false, updateScript: false), Is.True,
                    "bandeau seul : ce qui a encore quelque chose à faire");
                Assert.That(NodeSshScriptRules.Functions(SshScriptOpening.Cluster), Is.EqualTo((true, true)));
                Assert.That(NodeSshScriptRules.Functions(SshScriptOpening.Health), Is.EqualTo((true, false)));
            });
        }

        void Visible_ShouldKeepOnlyTheOpeningDatacenterExceptFromHealth()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NodeSshScriptRules.Visible(SshScriptOpening.Cluster, "dc-b", "dc-b", false), Is.True);
                Assert.That(NodeSshScriptRules.Visible(SshScriptOpening.Cluster, "dc-b", "dc-a", false), Is.False, "un autre datacenter");
                Assert.That(NodeSshScriptRules.Visible(SshScriptOpening.Cluster, "dc-b", "pbs1", true), Is.False, "un PBS");
                Assert.That(NodeSshScriptRules.Visible(SshScriptOpening.Datacenter, "dc-b", "dc-a", false), Is.False);
                Assert.That(NodeSshScriptRules.Visible(SshScriptOpening.Node, "dc-b", "dc-a", false), Is.False);
                Assert.That(NodeSshScriptRules.Visible(SshScriptOpening.Node, "dc-b", "dc-b", false), Is.True);
                Assert.That(NodeSshScriptRules.Visible(SshScriptOpening.Pbs, "pbs1", "pbs1", true), Is.True, "le PBS d'où la fenêtre s'ouvre");
                Assert.That(NodeSshScriptRules.Visible(SshScriptOpening.Pbs, "pbs1", "pbs2", true), Is.False, "un autre PBS");
                Assert.That(NodeSshScriptRules.Visible(SshScriptOpening.Pbs, "pbs1", "dc-b", false), Is.False, "un datacenter");
                Assert.That(NodeSshScriptRules.Visible(SshScriptOpening.Health, null, "dc-a", false), Is.True, "la Santé liste tout");
                Assert.That(NodeSshScriptRules.Visible(SshScriptOpening.Health, null, "pbs1", true), Is.True);
            });
        }

        void BlockedText_WhenTwoVersionsBehind_ShouldNameEachFeatureWithItsVersion()
        {
            var version = NodeSshRules.MinVersion(NodeSshCommand.HostFacts) - 1;

            var text = NodeSshScriptRules.BlockedText(version, withVersions: true);

            Assert.Multiple(() =>
            {
                Assert.That(text, Does.StartWith(F(Messages.NodeSshScript_Since, Messages.NodeSshScript_Feature_ZfsArc, NodeScriptVersion.Text(NodeSshRules.ZfsArcSince))),
                    "la plus récente d'abord : l'alerte ARC ZFS de la Santé (prod en 0.25.x : pas d'alerte avant la mise à jour du script)");
                Assert.That(text, Does.Contain(F(Messages.NodeSshScript_Since, Messages.NodeSshScript_Feature_PackagesAscii, NodeSshRules.PackagesAsciiSince)));
                Assert.That(text, Does.Contain(F(Messages.NodeSshScript_Since, Messages.NodeSshScript_Feature_Packages, NodeSshRules.PackagesSince)));
                Assert.That(text, Does.Contain(F(Messages.NodeSshScript_Since, Messages.NodeSshScript_Feature_WindowsKb, MsrcRules.Since)));
                Assert.That(text, Does.Contain(F(Messages.NodeSshScript_Since, Messages.NodeSshScript_Feature_SoftwareReasons, NodeSshRules.SoftwareReasonsSince)));
                Assert.That(text, Does.Contain(F(Messages.NodeSshScript_Since, Messages.NodeSshScript_Feature_Software, NodeSshRules.SoftwareSince)));
                Assert.That(text, Does.Contain(F(Messages.NodeSshScript_Since, Messages.NodeSshScript_Feature_NodeAdd, NodeSshRules.MinVersion(NodeSshCommand.HostFacts))));
                Assert.That(NodeSshScriptRules.BlockedText(version, withVersions: false),
                    Is.EqualTo($"{Messages.NodeSshScript_Feature_ZfsArc}, {Messages.NodeSshScript_Feature_PackagesAscii}, {Messages.NodeSshScript_Feature_Packages}, {Messages.NodeSshScript_Feature_WindowsKb}, {Messages.NodeSshScript_Feature_SoftwareReasons}, {Messages.NodeSshScript_Feature_Software}, {Messages.NodeSshScript_Feature_NodeAdd}"));
            });
        }

        void Work_ShouldGreyOfflineReinstallAndUpToDateHosts()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NodeSshScriptRules.Work(false, _Late, false, true, false), Is.EqualTo(SshScriptWork.Offline));
                Assert.That(NodeSshScriptRules.Work(true, 1, false, false, true), Is.EqualTo(SshScriptWork.Reinstall), "le bandeau demande aussi un script récent");
                Assert.That(NodeSshScriptRules.Work(true, _Target, false, true, false), Is.EqualTo(SshScriptWork.UpToDate));
                Assert.That(NodeSshScriptRules.Work(true, _Target, false, true, true), Is.EqualTo(SshScriptWork.Run), "bandeau encore là");
                Assert.That(NodeSshScriptRules.Work(true, _Target, true, true, true), Is.EqualTo(SshScriptWork.UpToDate), "bandeau déjà retiré");
                Assert.That(NodeSshScriptRules.Work(true, _Late, true, true, false), Is.EqualTo(SshScriptWork.Run));
                Assert.That(NodeSshScriptRules.Work(true, null, false, true, false), Is.EqualTo(SshScriptWork.Run), "version inconnue : relue d'abord");
                Assert.That(NodeSshScriptRules.Work(true, _Late, false, false, false), Is.EqualTo(SshScriptWork.UpToDate), "rien de coché");
            });
        }

        void GroupCountAndButton_ShouldCountHosts()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NodeSshScriptRules.GroupCount(1, 3, 0), Is.EqualTo(F(Messages.NodeSshScript_Count_One, 1, 3)));
                Assert.That(NodeSshScriptRules.GroupCount(0, 3, 0), Is.EqualTo(Messages.NodeSshScript_Count_None));
                Assert.That(NodeSshScriptRules.GroupCount(0, 0, 0), Is.EqualTo(Messages.NodeSshScript_Count_UpToDate));
                Assert.That(NodeSshScriptRules.GroupCount(2, 2, 1), Is.EqualTo(F(Messages.NodeSshScript_Count_Reinstall, F(Messages.NodeSshScript_Count_Many, 2, 2), 1)));
                Assert.That(NodeSshScriptRules.Button(0), Is.EqualTo(Messages.NodeSshScript_Button_None));
                Assert.That(NodeSshScriptRules.Button(1), Is.EqualTo(Messages.NodeSshScript_Button_One));
                Assert.That(NodeSshScriptRules.Button(5), Is.EqualTo(F(Messages.NodeSshScript_Button_Many, 5)));
            });
        }

        void Features_ShouldComeFromTheCommandsAndBeSortedNewestFirst()
        {
            var features = NodeSshScriptRules.Features;

            Assert.Multiple(() =>
            {
                Assert.That(features[0], Is.EqualTo(new NodeSshFeature(Messages.NodeSshScript_Feature_ZfsArc, NodeSshRules.ZfsArcSince)));
                Assert.That(features[1], Is.EqualTo(new NodeSshFeature(Messages.NodeSshScript_Feature_PackagesAscii, NodeSshRules.PackagesAsciiSince)));
                Assert.That(features[2], Is.EqualTo(new NodeSshFeature(Messages.NodeSshScript_Feature_Packages, NodeSshRules.PackagesSince)));
                Assert.That(features.Single(f => f.Label == Messages.NodeSshScript_Feature_NodeAdd).Since,
                    Is.EqualTo(NodeSshRules.MinVersion(NodeSshCommand.HostFacts)));
                Assert.That(features.Select(f => f.Since), Is.Ordered.Descending);
                Assert.That(features.All(f => f.Since <= _Target), Is.True, "aucune lecture n'attend une version que l'application n'a pas");
            });
        }

        void HealthTitle_ShouldCountNodesAndNameTheBlockedFeatures()
        {
            var late = _Late;

            Assert.Multiple(() =>
            {
                Assert.That(NodeSshScriptRules.HealthTitle([late, late, late]),
                    Is.EqualTo(F(Messages.Sante_SshScript_Blocked, F(Messages.Sante_SshScript_Many, 3), NodeSshScriptRules.BlockedText(late, false))));
                Assert.That(NodeSshScriptRules.HealthTitle([1]), Is.EqualTo(F(Messages.Sante_SshScript_Blocked, Messages.Sante_SshScript_One, Messages.NodeSshScript_AllButUpgrade)));
                Assert.That(NodeSshScriptRules.HealthDetail([late]), Is.EqualTo(F(Messages.Sante_SshScriptDetail, NodeSshScriptRules.BlockedText(late, false))));
                Assert.That(NodeSshScriptRules.HealthNote(1), Is.EqualTo(F(Messages.NodeSshScript_Row_Reinstall, 1)));
                Assert.That(NodeSshScriptRules.PointTitle(3), Is.EqualTo(F(Messages.DcSheet_SshScript_Many, 3)));
            });
        }

        void NotInstalled_ShouldOnlyApplyToADatacenterWithoutAnyJoinedHost()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NodeSshScriptRules.NotInstalled(SshScriptOpening.Cluster, 0), Is.True);
                Assert.That(NodeSshScriptRules.NotInstalled(SshScriptOpening.Datacenter, 0), Is.True);
                Assert.That(NodeSshScriptRules.NotInstalled(SshScriptOpening.Node, 0), Is.True);
                Assert.That(NodeSshScriptRules.NotInstalled(SshScriptOpening.Cluster, 2), Is.False);
                Assert.That(NodeSshScriptRules.NotInstalled(SshScriptOpening.Health, 0), Is.False);
            });
        }

        void Chip_ShouldOnlyShowForALateScript()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NodeSshScriptRules.Chip(_Target - 2), Is.EqualTo(F(Messages.NodeSshScript_ChipUpdate, NodeScriptVersion.Text(_Target - 2), NodeScriptVersion.Text(_Target))));
                Assert.That(NodeSshScriptRules.Chip(1), Is.EqualTo(F(Messages.NodeSshScript_ChipReinstall, 1)));
                Assert.That(NodeSshScriptRules.Chip(_Target), Is.Null);
                Assert.That(NodeSshScriptRules.Chip(null), Is.Null);
            });
        }

        void Button_ShouldSayWhatWillReallyRun()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NodeSshScriptRules.Button(0, 0, anyWork: false), Is.EqualTo(Messages.NodeSshScript_Button_AllCurrent), "tout est à jour");
                Assert.That(NodeSshScriptRules.Button(4, 0, anyWork: true), Is.EqualTo(F(Messages.NodeSshScript_Button_NagMany, 4)), "scripts à jour : seul le bandeau");
                Assert.That(NodeSshScriptRules.Button(4, 2, anyWork: true), Is.EqualTo(F(Messages.NodeSshScript_Button_Many, 4)));
                Assert.That(NodeSshScriptRules.Button(4, 4, anyWork: true, nagHosts: 4), Is.EqualTo(F(Messages.NodeSshScript_Button_WithNag, F(Messages.NodeSshScript_Button_Many, 4))), "script and banner: both are said");
                Assert.That(NodeSshScriptRules.Button(0, 0, anyWork: true), Is.EqualTo(Messages.NodeSshScript_Button_None));
                Assert.That(NodeSshScriptRules.Button(3, 3, anyWork: true, pbs: 1), Is.EqualTo(F(Messages.NodeSshScript_Button_Mixed, F(Messages.NodeSshScript_Nodes_Many, 2), 1)), "un PBS n'est pas un nœud");
                Assert.That(NodeSshScriptRules.Button(1, 1, anyWork: true, pbs: 1), Is.EqualTo(Messages.NodeSshScript_Button_PbsOne));
            });
        }

        void ShowInstallCommand_ShouldFollowReinstallOrAnEmptyScopedDatacenter()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NodeSshScriptRules.ShowInstallCommand(true, false, 3), Is.True, "script à recoller");
                Assert.That(NodeSshScriptRules.ShowInstallCommand(false, true, 0), Is.True, "datacenter demandé sans hôte joint");
                Assert.That(NodeSshScriptRules.ShowInstallCommand(false, true, 2), Is.False);
                Assert.That(NodeSshScriptRules.ShowInstallCommand(false, false, 0), Is.False, "sans filtre : comme avant");
            });
        }

        void Blocked_WhenTheTargetMoves_ShouldFollowItRatherThanAFixedNumber()
        {
            // A script version after the last known function, which brings no read: the previous version no longer has anything blocked.
            Assert.Multiple(() =>
            {
                Assert.That(NodeSshScriptRules.Blocked(NodeSshRules.PackagesAsciiSince, NodeSshRules.PackagesAsciiSince + 1), Is.Empty);
                Assert.That(NodeSshScriptRules.Blocked(NodeSshRules.SoftwareSince - 1, NodeSshRules.SoftwareSince + 1).Select(f => f.Label),
                    Does.Contain(Messages.NodeSshScript_Feature_Software));
            });
        }

        void Waiting_ShouldSayWhatIsBlockedUntilTheUpdate()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NodeSshScriptRules.Waiting(_Late), Is.EqualTo(F(Messages.NodeSshScript_Waiting, NodeSshScriptRules.BlockedText(_Late, true))));
                Assert.That(NodeSshScriptRules.Waiting(1), Is.EqualTo(F(Messages.NodeSshScript_WaitingReinstall, Messages.NodeSshScript_AllButUpgrade)));
                Assert.That(NodeSshScriptRules.Waiting(_Target), Is.Null);
            });
        }

        void BlockedText_WhenSeveralHosts_ShouldUseTheOldestVersion()
        {
            var older = NodeSshRules.MinVersion(NodeSshCommand.HostFacts) - 1;

            Assert.Multiple(() =>
            {
                Assert.That(NodeSshScriptRules.BlockedText([_Late, older, null]), Is.EqualTo(NodeSshScriptRules.BlockedText(older, withVersions: false)));
                Assert.That(NodeSshScriptRules.BlockedText([_Late, 1]), Is.EqualTo(Messages.NodeSshScript_AllButUpgrade));
            });
        }

        void Blocked_WhenTheScriptIsOneVersionBehind_ShouldListOnlyWhatTheTargetBrings()
        {
            var blocked = NodeSshScriptRules.Blocked(_Late);

            Assert.That(blocked.All(f => f.Since == _Late + 1), Is.True);
        }

        void Blocked_WhenUnknownCurrentOrNewer_ShouldBeEmpty(int? version) =>
            Assert.That(NodeSshScriptRules.Blocked(version), Is.Empty);

        void BlockedText_WhenTheScriptMustBePastedAgain_ShouldSayEverythingButUpgrade() =>
            Assert.That(NodeSshScriptRules.BlockedText(1, withVersions: true), Is.EqualTo(Messages.NodeSshScript_AllButUpgrade));
    }
}
