using System.Reflection;
using System.Text.Json.Nodes;
using ModelContextProtocol.Server;
using Wilco.Api.Mcp;
using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Texts of the MCP reads of AI, connectors and settings: never the value of a secret.</summary>
[TestFixture]
public sealed class InfraMcpRulesLectReglagesTests
{
    private static readonly IReadOnlySet<string> _NoSecrets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    private sealed record Provider
    {
        public string ClientId { get; init; } = "";
        public bool HasSecret { get; init; }
        public int? SecretDaysLeft { get; init; }
        public string Secret { get; init; } = "";
        public string ClientSecret { get; init; } = "";
        public string Password { get; init; } = "";
    }

    [Test]
    public void Describe_WhenSecretFlagsAreAsked_ShouldShowSetOrNotSetNeverTheValue()
    {
        var provider = new Provider { ClientId = "abc", HasSecret = true, SecretDaysLeft = 12, Secret = "hunter2", ClientSecret = "s3cr3t", Password = "pw" };

        var shown = InfraMcpRules.Describe(provider, 10, true);
        var hidden = InfraMcpRules.Describe(provider, 10);

        Assert.Multiple(() =>
        {
            Assert.That(shown, Does.Contain("Has secret").And.Contain("Secret days left").And.Contain("12").And.Contain("abc"));
            Assert.That(shown, Does.Not.Contain("hunter2").And.Not.Contain("s3cr3t").And.Not.Contain("pw"));
            Assert.That(hidden, Does.Not.Contain("Has secret").And.Not.Contain("hunter2"), "sans l'option, le rendu des lots d'avant ne change pas");
        });
    }

    private sealed record NodeLoad
    {
        public double CpuUsage { get; init; }
        public long MemUsed { get; init; }
    }

    /// <summary>"Cpu usage : 0,14 · Mem used : 34861723648"; a share as %, a memory in a readable unit.</summary>
    [Test]
    public void Describe_WhenARatioAndAMemoryAreRead_ShouldGiveAPercentAndReadableBytes() =>
        Assert.That(InfraMcpRules.Describe(new NodeLoad { CpuUsage = 0.14, MemUsed = 34861723648 }, 10), Does.Contain("14 %").And.Contain("32,5 Go").And.Contain("Charge CPU"));

    // "date : (year : 2026 · … day number : 739920)"; a date alone reads as the caller's short date.
    [Test]
    public void Describe_WhenADateOnlyIsRead_ShouldGiveTheShortDate() =>
        Assert.That(InfraMcpRules.Describe(new HostBackupNightDto { Date = new DateOnly(2026, 11, 1) }, 10), Does.Contain("01/11/2026").And.Not.Contain("day number"));

    // Properties returned by the MCP reads (get_node, list_jobs…).
    private const string _Dumped = "Access Active ActiveState ActiveUrl Address AdminUser ApiUrl ArmedByDefault At BootMode By Bytes Capacity Ceph CephRuleMissing "
                                  + "CloudInitUser Cluster ClusterName ClusterRamGb Color Cores Count Cpu CpuCores CpuCount CpuPeak CpuPeakAt CpuUsage Created CreatedAt "
                                  + "CreatedBy Datacenter DatacenterEnabled DatacenterId DatacenterName Digest Disk DiskBytes DiskPeak DiskTotal DiskType DiskUsed Done "
                                  + "Enabled EndedAt EndedBy EnvironmentId EnvironmentName Environments Extensions FreeGb GuacamoleEnabled Guests GuestsPeak GuestsRunning "
                                  + "GuestsTotal GuestsUnread GuestsUsedBytes Gui HasKey Health Host HostPeak HostPeakAt HostPeakCores HostTotal HostsTotal Id In "
                                  + "InfraRamTotalGb InfraRamUsedGb IsArmed IsDefault IsLocal IsRunning IsTemplate Kernel Key Kind Labo LaboEnvironments LaboRamGb "
                                  + "LaboRamMaxGb LaboRamMaxMb LastBackup LastRunAt LastRunState Level LocalNetwork Max MaxAt MaxEnvironments MaxExtensions MemPeak "
                                  + "MemPeakAt MemTotal MemTotalMb MemUsed MemUsedMb Missing Mode Name Network Node NodeRamGb Number OsName OsType Out OwnerName "
                                  + "ParallelMax ParallelPerNode Peak PeakAt PeakCores Points PolicyIn PolicyOut Pool PoolName Pools PrincipalType Protection RamTotalGb "
                                  + "RamUsedGb Reachable RequestedBy RequestedById RequesterId RequesterName RoleName RunAt Running RunningCount RunningKernel SectionId "
                                  + "SectionName ShutdownPolicy Size SizeBytes Skip Slow Ssh Started StartedAt State Status Steps Template TemplateName TemplateVmId "
                                  + "Title TotalBytes Unread UpdatedAt UpdatedBy Used UsedBytes UsedPeak VerifyTls VmId VmRunning VmTotal WorstDatacenter WorstNode";

    /// <summary>
    ///     The reads said "Cpu usage", "Is armed" and "NoRule"; each property they return has its label in
    ///     Messages.resx, and so does each value of the enumerations carried by these properties, in French and English.
    /// </summary>
    [Test]
    public void DescribeLabel_WhenAPropertyOrAnEnumValueOfTheReadsIsDumped_ShouldComeFromTheResources()
    {
        var english = Messages.ResourceManager.GetResourceSet(System.Globalization.CultureInfo.GetCultureInfo("en"), true, false);
        var missing = (_Dumped + " " + _DumpedSwept).Split(' ').Where(n => InfraMcpRules.PropertyLabel(n) is null || english?.GetString("Mcp_Prop_" + n, true) is not { Length: > 0 }).ToList();
        missing.AddRange(DumpedEnums().SelectMany(t => Enum.GetNames(t).Select(v => (Type: t, Value: v)))
            .Where(e => InfraMcpRules.ValueLabel(e.Type, e.Value) is null || english?.GetString($"Mcp_Val_{e.Type.Name}_{e.Value}") is not { Length: > 0 })
            .Select(e => $"{e.Type.Name}.{e.Value}"));

        Assert.That(missing, Is.Empty, string.Join(" ", missing));
        // Text codes rendered by their label ("months", "nothing to reduce"), free text as is.
        Assert.That((InfraMcpRules.CodeLabel("Timeframe", "month"), InfraMcpRules.CodeLabel("Reason", "no-history") is not null, InfraMcpRules.CodeLabel("Reason", "Disque plein")),
            Is.EqualTo(("mois", true, (string?)null)));
    }

    // The properties that remained in English in the outputs of the reads reviewed.
    private const string _DumpedSwept = "AccessDenied Action AddDeviceIp Advanced Agent Alerts Alias AllocateMissing Allocated AllocatedAll AllocatedRunning Allowed ApplyLatencyMs "
                                        + "ArcBytes AuditMissing Author AutoIp AutoShutdown Autostart Available Average BackfillfullRatio BalloonDisabled Basis BasisNote Blocked "
                                        + "Bridge BridgePorts BuiltinKey BulkOpen BulkSize ByApplication CacheDropAvailable CacheExcluded CanClean CanPowerOn CanRepair "
                                        + "CanRestartService CanSkipShutdown CarriesGateway Category Cause CeilingGb CeilingSource CephInstalled CephUpdate Certificate "
                                        + "CertificateWarningDays CertificatesExpiring Change Check CheckCommand Checked CheckedAt Cidr CleanAt CloudbaseInit ClusterRamMaxPercent "
                                        + "Clustered Clusters Code Comment Comments CommitLatencyMs Compress Configured ConfirmedAt Contact Content Controller Corosync Counters "
                                        + "CoveredFrom CoveredTo CpuCritical CpuDiffers CpuModel CpuOvercommit CpuPercent CpuWarning CreatedLast30Days CreationUnknown Critical "
                                        + "CrushWeight CustomColor Cve Datacenters Datastore Datastores Date Day DayStartHour Days DaysLeft DeadlineHour DecidedAt DecidedBy "
                                        + "DedupFactor Default DefaultDevice DefaultGateway DefaultGovernor DefaultInterval DeleteAt Deleted DeletedAt DeletedBy DeployedBy "
                                        + "Description Detail DevPath Device DeviceClass Dhcp Disabled DiskRead DiskWrite DisplayName DmCrypt Down Dport DurationSeconds EarlierCount "
                                        + "Eligible Email EnableFirewall End EndNote EndpointId EndpointKind EndpointName Engine Entries EnvironmentExists Episodes Error Errors "
                                        + "Essential Established EstimatedFull EstimatedMinutes Exists ExitStatus ExpiresAt ExtensionDays ExtensionsLeft ExtraPeople ExtraRamGb "
                                        + "FactsReadAt Failed Failles FailureMessage Family File Filename Fingerprint FinishedAt Firewall FirstSeen Fits FitsWithoutReserve FixedAt "
                                        + "FleecingStorage FreeIps FreeLow From FromDatacenterId FromId FromWilco FullRatio Function Gateway GatewayKind GeneratedAt GovernorChosen "
                                        + "GovernorDeviates Gpt GraceDays Granted Group GroupCount GrowthGbPerWeek GuestCount GuestName GuestUsedBytes GuestsProxmoxBytes GuestsRead "
                                        + "GuestsWithFirewall Ha HaGuestsRunning HaManaged HaMaster HaMasterNode HaResources HaRestart HaRestartMem HasCredentials HasDataPool HasOsds "
                                        + "HasPassword HasPendingConfig HasQuorum HasStats Hint HistoryDays HopCount HostP95Cores HostP99Cores Hour HourlyCost Hours "
                                        + "HoursSavedLast30Days Href Hypotheses InQuorum InWindow IncludeRam Infos InfraMonthlyCost Initialized Installed InstalledKernel "
                                        + "InstalledVersion Interface IntervalHours IoWait IoWaitPeak IoWaitPercent IowaitP95 IowaitPeak Ip IpFrom IpTo Ipam IsEmpty IsFinished IsFull "
                                        + "IsPaused IsPbs IsStopped Issuer Items Job JobEnabled JobId JobTitle Jobs JobsReadable Joined KeepLast KeepMonthly KeepWeekly KeepsSomething "
                                        + "KernelRelease KernelUpdatePending KernelVersion Known KnownInstalled KsmShared KsmSharedBytes Label LaboCeilingGb LaboMonthlyCost "
                                        + "LaboPeople LaboReservedMb LaboStoppedMb LastFailure LastFinishedAt LastFull LastGc LastGcStatus LastJobId LastLoginAt LastOutcome "
                                        + "LastRunEnd LateRuns LifetimeDays Lines Link LinkedClone LoadAverage LoadPeak Local Locking LogLevelForward LogLevelIn LogLevelOut Login "
                                        + "LoginReserved LongestMinutes LongestSeconds LossAbsorbable LossSummary LossToAbsorb LossUsedMem LossVerdict Lost LrmState Macro MainGateway "
                                        + "Maintenance Manager ManagerRole Manual ManualRestart ManualRestartMem Many MarginPercent Marks MasterNode MaxDays MaxMemoryMb "
                                        + "MaxOccurrences MemToAbsorb MemUnknown MemUsageAfter Member MemoryMb Message MetadataRatio MetadataSize MetadataUsed Method Mhz Mine "
                                        + "MinutesSavedPerEnvironment Missed MissingOptional MissingRequired Model ModelName Monitor MonsDown MonthlyCost Moving Ms MustChangePassword "
                                        + "MuteSeconds AppVersion Nag NagRemovalWanted NagRemoved NameSource NearfullRatio NetIn NetOut NetworkGuessed NextRun NextRunAt Nftables "
                                        + "NightlyReset NightlyResetHour NoKvm NoManagementCard NodeLossBreaksQuorum NodeNames NodeRamMaxPercent Nodes NodesNeeded NodesOnline "
                                        + "NodesTotal NotAfter NotBefore Note NotesTemplate Ok OldVersion Online OnlineNodes Operation OperationNumber Optional Origin OsLabel "
                                        + "OsdBySsh OsdEncrypted OsdId Osds Other OtherVmsRamGb Outcome OutsideGuestsAtHostPeak Overcommit OwnerId P95 P99 Package Packages Page "
                                        + "Partial PasswordChangedAt Path Paused PeakRatio PeakVcpu PendingConfigChanges PendingMb PendingUpdates People PermissionsRead Pgs PgsClean "
                                        + "PgsComplete PgsTotal PointsAbove PolicyForward PoolsToAdjust Port Ports Power Present Privilege ProbeSourceUsed Product Profile "
                                        + "ProjectionDays ProposeInstall ProposeManager ProposeMonitor Proto Proxmox ProxmoxUsedBytes ProxmoxUser Proxy PtyRefused Purchase Purpose "
                                        + "PveVersion QDevice Quorate Quorum QuorumOnline QuorumTotal RamConfiguredGb RamCostPerGbMonth RamCritical RamFits RamFitsConfigured "
                                        + "RamFitsUsed RamGb RamOvercommit RamPerPersonGb RamPercent RamSpreadThresholdPoints RamWarning Rank Ratio RatioAll RatioRunning Raw RawTotal "
                                        + "RawUsed ReachedBy Read ReadAt ReadBytesPerSecond ReadOpsPerSecond Readable Reads Reason Reboot RebootRequired Reboots Recommended "
                                        + "RecoverableBytes RegistryEmpty RemainingGb ReminderDays ReminderTeams Repeat RepeatMissed Repository RequesterHasMail Required "
                                        + "ReservePercent ReservedGb Response Reweight Risk Roi Role RootAvailable RootTotal RootUsed RoutesReadAt Rules RunningGuestCount "
                                        + "RunningIsSetup Schedule ScheduledAt Scope Scoped ScriptState ScriptVersion Seconds Section Security Selection SemaphoreConfigured Serial "
                                        + "Served Server ServerId ServerName Set Severity Share Shared SharedStorage ShowButton ShutdownHour ShutdownSkipped Simulated Since "
                                        + "SingleSite Smart SnapMinutes SnapshotCount SnapshotName SnapshotWithRam Snapshots Snat Sockets Source SourceId SourceName SshUser Start "
                                        + "StatsUnavailable StatusReadable SteadyLatencyMs Step StepSeconds Stopped Storage StorageCostPerTbMonth StorageCriticalPercent StoragePeak "
                                        + "StorageTotal StorageTotalTb StorageUsed StorageUsedTb StorageWarningPercent Store Stored Subject Subscription Support SurvivesNodeLoss "
                                        + "SwapPeak SwapTotal SwapUsed Tag Tags TargetCount TargetId TargetKey TargetKind TargetLabel TargetMb TargetName Targets TasksReadable "
                                        + "TasksUnread Team Templates Text Threads ThresholdGb Time Timeframe TlsFingerprint To ToCheck ToDatacenterId ToUpdate TokenId Tool Total "
                                        + "TotalIps TotalSeconds Totals Trigger Truncated Trusted Tunnels TwoNodesWithoutQDevice Type Unblock UnitState UnknownMinutes "
                                        + "UnknownUsedGuests Up UpToDate Update Updates Upid UpperBound UptimeConfigured UptimeSeconds UsageReadable UsedFraction UsedRatio Username "
                                        + "Value ValueSavedLast30Days Variables VcpuAll VcpuRunning Vcpus Vendor Verdict Version Versions VlanAware VlanId VlanPerEnvironment "
                                        + "VlanRangeEnd VlanRangeStart VlanTag Vlans VmIdTaken VmIds VmName Vms Vnet Vpn VpnDown VpnState VramAll VramRunning VulnerabilityId "
                                        + "Vulnerable WantedGovernor Warned Warning Warnings What When Wilco WilcoAddress Windows WriteBytesPerSecond WriteOpsPerSecond Writers Zone"
                                        // Nodes, hardware of a node, Defender, maintenance simulation.
                                        + " Arming BackupDefaults HealthThresholds VendorDevice ClassName IommuGroup Problem Summary"
                                        // Plan of the Ceph restart on a node.
                                        + " Answer Refusals Mds MdsActive MdsStandby KeyMissing CanRestart";

    // The MCP read tools.
    private const string _DumpedTools = "get_accounts_users get_audit_datacenters get_backup_planner get_ceph_alerts get_ceph_consistency get_ceph_create_plan get_ceph_datacenters "
                                        + "get_ceph_encryption get_ceph_failures get_ceph_log get_ceph_osd get_ceph_pause get_ceph_plan get_client_visible get_clients_overview "
                                        + "get_datacenter_backup get_datacenter_nodes get_firewall get_firewall_node get_guests_bulk_migration_plan get_guests_delete_plan "
                                        + "get_health_decisions get_health_history get_health_replication_plan get_health_status get_job_history get_lab_admin_datacenters "
                                        + "get_lab_admin_quotas get_lab_admin_settings get_lab_admin_template_access get_lab_capacity get_lab_extension_requests get_lab_pool "
                                        + "get_load_report get_network_report get_node get_node_disks get_node_interfaces get_node_services get_node_setting get_node_ssh_script "
                                        + "get_node_tasks get_node_tuning_datacenter get_pbs_config get_pbs_history get_pbs_overview get_pbs_overviews get_pbs_tasks get_pbs_updates "
                                        + "get_pilotage get_ram_reclaim_analyse get_relocation_plan get_report_history_runs get_report_summary get_sdn get_task_gone_guest_life "
                                        + "get_task_guest_life get_tool_capacity get_tool_updates get_vulnerability_ports get_vulnerability_search list_datacenters_nodes "
                                        + "list_firewall_profile list_jobs list_planner list_trash preview_maintenance_from_body get_ceph_restart_plan";

    /// <summary>Enumerations of the objects returned by these tools (return of the reused action, properties, lists and sub-objects).</summary>
    private static IReadOnlyList<Type> DumpedEnums()
    {
        var found = new HashSet<Type>();
        var seen = new HashSet<Type>();

        void Walk(Type type)
        {
            type = Nullable.GetUnderlyingType(type) ?? type;
            if (type.IsEnum)
                found.Add(type);
            else if (type.IsGenericType && type.GetGenericArguments().Length > 0 && type != typeof(string) && typeof(System.Collections.IEnumerable).IsAssignableFrom(type))
                foreach (var argument in type.GetGenericArguments())
                    Walk(argument);
            else if (type.IsArray)
                Walk(type.GetElementType()!);
            else if (type.IsClass && type != typeof(string) && type.Namespace?.StartsWith("System", StringComparison.Ordinal) != true && seen.Add(type))
                foreach (var property in type.GetProperties().Where(p => p.GetIndexParameters().Length == 0 && p.GetCustomAttribute<System.Text.Json.Serialization.JsonIgnoreAttribute>() is null))
                    Walk(property.PropertyType);
        }

        foreach (var method in McpToolClasses.Infra.SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)))
            if (method.GetCustomAttribute<McpServerToolAttribute>() is { Name: { } name } && _DumpedTools.Split(' ').Contains(name) && method.GetCustomAttribute<McpMirrorAttribute>() is { } mirror)
            {
                var response = mirror.Method.ReturnType.GetGenericArguments().FirstOrDefault()?.GetGenericArguments().FirstOrDefault();
                if (response?.GetGenericArguments().FirstOrDefault() is { } data)
                    Walk(data);
            }

        return [.. found.OrderBy(t => t.Name, StringComparer.Ordinal)];
    }

    /// <summary>An agent reads why a node is refused, not the word "No" next to an empty list.</summary>
    [Test]
    public void Describe_WhenACandidateNodeCarriesItsCheck_ShouldSayTheVerdictAndTheReasons()
    {
        var reason = new MoveReason(MoveCodes.StorageMissing, true, new Dictionary<string, string> { ["host"] = "pve-02", ["storage"] = "local-zfs" });

        var text = InfraMcpRules.Describe(new { Candidates = new[] { new MigrationCandidate { Node = "pve-02", Move = new MoveCheck { Reasons = [reason] } } } }, 10);

        Assert.That(text, Does.Contain(MoveTexts.Sentence(reason)).And.Contain(InfraMcpRules.ValueLabel(typeof(MoveVerdict), "No")!));
    }

    [Test]
    public void Describe_WhenTheSecretFlagsOptionReachesAListOfObjects_ShouldKeepHidingTheStringSecrets()
    {
        var text = InfraMcpRules.Describe(new[] { new Provider { ClientId = "one", HasSecret = true, Secret = "hunter2" } }, 10, true);

        Assert.That(text, Does.Contain("one").And.Contain("Has secret").And.Not.Contain("hunter2"));
    }

    [Test]
    public void MaskVariables_WhenTheCatalogOrTheNameSaysSecret_ShouldMaskTheValueAtEveryLevel()
    {
        var json = """{"CLIENT":"acme","db_password":"p4ss","Custom":"cust","nested":{"apiToken":"tok","list":[{"secretKey":"k","ok":"fine"}]},"arr":["a"]}""";

        var masked = JsonNode.Parse(InfraMcpRules.MaskVariables(json, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "custom" })!)!;

        Assert.Multiple(() =>
        {
            Assert.That(masked["CLIENT"]!.ToString(), Is.EqualTo("acme"));
            Assert.That(masked["db_password"]!.ToString(), Is.EqualTo(InfraMcpRules.SecretMask));
            Assert.That(masked["Custom"]!.ToString(), Is.EqualTo(InfraMcpRules.SecretMask));
            Assert.That(masked["nested"]!["apiToken"]!.ToString(), Is.EqualTo(InfraMcpRules.SecretMask));
            Assert.That(masked["nested"]!["list"]![0]!["secretKey"]!.ToString(), Is.EqualTo(InfraMcpRules.SecretMask));
            Assert.That(masked["nested"]!["list"]![0]!["ok"]!.ToString(), Is.EqualTo("fine"));
        });
    }

    [Test]
    public void MaskVariables_WhenTheTextIsNotJsonOrEmpty_ShouldNotRenderUnknownTextOrInventOne()
    {
        Assert.Multiple(() =>
        {
            Assert.That(InfraMcpRules.MaskVariables("token=abc", _NoSecrets), Is.EqualTo(InfraMcpRules.SecretMask));
            Assert.That(InfraMcpRules.MaskVariables(null, _NoSecrets), Is.Null);
            Assert.That(InfraMcpRules.MaskVariables("  ", _NoSecrets), Is.EqualTo("  "));
        });
    }

    [Test]
    public void Masked_WhenATaskOrAnEnvironmentCarriesSecretVariables_ShouldHideTheirValues()
    {
        var task = new SemaphoreTaskDto { Id = 1, ProjectId = 2, TemplateId = 3, ExtraVarsJson = """{"password":"p4ss","who":"me"}""" };
        var environment = new SemaphoreEnvironmentDto { Id = 1, ProjectId = 2, Name = "prod", ExtraVarsJson = """{"api_key":"k3y","zone":"a"}""" };

        var text = InfraMcpRules.Describe(new object[] { InfraMcpRules.Masked(task, _NoSecrets), InfraMcpRules.Masked(environment, _NoSecrets) }, 10);

        Assert.Multiple(() =>
        {
            Assert.That(text, Does.Contain("me").And.Contain("zone"));
            Assert.That(text, Does.Not.Contain("p4ss").And.Not.Contain("k3y"));
        });
    }

    [Test]
    public void GatusYamlLines_WhenARequestCarriesHeadersAndABody_ShouldHideTheirValuesAndKeepTheRest()
    {
        const string yaml = "endpoints:\n  - name: \"api\"\n    url: \"https://x/y\"\n    body: \"{\\\"t\\\":\\\"tok-body\\\"}\"\n    headers:\n      \"Authorization\": \"Bearer tok-head\"\n"
                            + "      \"X-Other\": \"v\"\n    conditions:\n      - \"[STATUS] == 200\"\n    ssh:\n      password: \"${WILCO_SSH_1}\"\n";

        var text = string.Join('\n', InfraMcpRules.GatusYamlLines(yaml));

        Assert.Multiple(() =>
        {
            Assert.That(text, Does.Not.Contain("tok-body").And.Not.Contain("tok-head").And.Not.Contain("\"v\""));
            Assert.That(text, Does.Contain("\"Authorization\": " + InfraMcpRules.SecretMask).And.Contain("headers:").And.Contain("https://x/y").And.Contain("[STATUS] == 200").And.Contain("${WILCO_SSH_1}"));
        });
    }

    [Test]
    public void GatusConfig_WhenTheFileIsLongerThanTheLimit_ShouldCutItAndKeepTheFacts()
    {
        var config = new GatusConfigDto { Yaml = string.Join('\n', Enumerable.Range(1, 30).Select(i => "line" + i)), Variables = ["WILCO_TEAMS_DEFAULT"], Sha256 = "abc123" };

        var text = InfraMcpRules.GatusConfig(config, 5);

        Assert.Multiple(() =>
        {
            Assert.That(text, Does.Contain("abc123").And.Contain("WILCO_TEAMS_DEFAULT").And.Contain("line1").And.Contain("line5").And.Not.Contain("line6"));
            Assert.That(text, Does.Contain(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Mcp_List_More, 25)));
        });
    }

    [Test]
    public void SemaphoreOutput_WhenTheLogIsEmptyOrLongerThanTheLimit_ShouldSayNoneOrKeepTheLastLinesWithoutSecrets()
    {
        var log = Enumerable.Range(1, 10).Select(i => new SemaphoreOutputLine { Time = DateTimeOffset.UnixEpoch.AddSeconds(i), Output = "out" + i }).ToList();
        // A playbook that prints a secret does not give it to the agent (lines masked like the follow-up of a client).
        log[^1] = log[^1] with { Output = "out10 password=Hunter2Secret" };

        var cut = InfraMcpRules.SemaphoreOutput(log, 3);

        Assert.Multiple(() =>
        {
            Assert.That(InfraMcpRules.SemaphoreOutput([], 3), Is.EqualTo(Messages.Mcp_List_Empty));
            Assert.That(cut, Does.Contain("out10").And.Contain("out8").And.Not.Contain("out7").And.Not.Contain("Hunter2Secret"));
            Assert.That(cut, Does.StartWith(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Mcp_List_Earlier, 7)));
        });
    }

    [Test]
    public void Describe_WhenTheListsOfTheSettingsAreEmptyOrOverTheLimit_ShouldSayNoneOrCutAtTheLimit()
    {
        var hooks = Enumerable.Range(1, 3).Select(i => new WebhookDto { Id = "id" + i, Name = "hook" + i, HasSecret = true }).ToList();

        var cut = InfraMcpRules.Describe(hooks, 2, true);

        Assert.Multiple(() =>
        {
            Assert.That(InfraMcpRules.Describe(Array.Empty<WebhookDto>(), 2, true), Is.EqualTo(Messages.Mcp_List_Empty));
            Assert.That(cut, Does.Contain("hook1").And.Contain("hook2").And.Not.Contain("hook3"));
            Assert.That(cut, Does.Contain(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Mcp_List_More, 1)));
        });
    }
}
