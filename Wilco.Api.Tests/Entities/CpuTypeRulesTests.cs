using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     CPU type of a VM: the best one common to the hosts, on real cpuinfo (/proc/cpuinfo flags from Proxmox VE 8 and 9, Intel and
///     AMD, mixed or not) and the list of types accepted by each node.
/// </summary>
[TestFixture]
public sealed class CpuTypeRulesTests
{
    private const string Base =
        "fpu vme de pse tsc msr pae mce cx8 apic sep mtrr pge mca cmov pat pse36 clflush mmx fxsr sse sse2 ht syscall nx pdpe1gb rdtscp lm constant_tsc "
        + "rep_good nopl nonstop_tsc cpuid aperfmperf pni pclmulqdq monitor ssse3 fma cx16 pcid sse4_1 sse4_2 x2apic movbe popcnt aes xsave avx f16c rdrand "
        + "lahf_lm abm 3dnowprefetch";

    /// <summary>AMD EPYC 7302P (Rome, Zen 2).</summary>
    private const string Rome = Base
                                + " cmp_legacy svm extapic cr8_legacy sse4a misalignsse osvw ibs skinit wdt tce topoext perfctr_core perfctr_nb bpext perfctr_llc "
                                + "mwaitx cpb cat_l3 cdp_l3 hw_pstate ssbd mba ibrs ibpb stibp vmmcall fsgsbase bmi1 avx2 smep bmi2 cqm rdt_a rdseed adx smap "
                                + "clflushopt clwb sha_ni xsaveopt xsavec xgetbv1 xsaves cqm_llc cqm_occup_llc cqm_mbm_total cqm_mbm_local clzero irperf "
                                + "xsaveerptr rdpru wbnoinvd amd_ppin arat npt lbrv svm_lock nrip_save tsc_scale vmcb_clean flushbyasid decodeassists "
                                + "pausefilter pfthreshold avic v_vmsave_vmload vgif v_spec_ctrl umip rdpid overflow_recov succor smca sme sev sev_es";

    /// <summary>AMD EPYC 7313P (Milan, Zen 3).</summary>
    private const string Milan = Base
                                 + " cmp_legacy svm extapic cr8_legacy sse4a misalignsse osvw ibs skinit wdt tce topoext perfctr_core perfctr_nb bpext "
                                 + "perfctr_llc mwaitx cpb cat_l3 cdp_l3 invpcid_single hw_pstate ssbd mba ibrs ibpb stibp vmmcall fsgsbase bmi1 avx2 smep "
                                 + "bmi2 erms invpcid cqm rdt_a rdseed adx smap clflushopt clwb sha_ni xsaveopt xsavec xgetbv1 xsaves cqm_llc cqm_occup_llc "
                                 + "cqm_mbm_total cqm_mbm_local clzero irperf xsaveerptr rdpru wbnoinvd amd_ppin brs arat npt lbrv svm_lock nrip_save "
                                 + "tsc_scale vmcb_clean flushbyasid decodeassists pausefilter pfthreshold v_vmsave_vmload vgif v_spec_ctrl umip pku ospke "
                                 + "vaes vpclmulqdq rdpid overflow_recov succor smca fsrm debug_swap";

    /// <summary>AMD EPYC 9354P (Genoa, Zen 4).</summary>
    private const string Genoa = Milan
                                 + " avx512f avx512dq avx512ifma avx512cd avx512bw avx512vl avx512_bf16 perfmon_v2 ibrs_enhanced cppc x2avic vnmi avx512vbmi "
                                 + "avx512_vbmi2 gfni avx512_vnni avx512_bitalg avx512_vpopcntdq la57 flush_l1d";

    /// <summary>Intel Xeon Gold 6338 (Ice Lake SP), TSX disabled by the kernel (neither hle nor rtm).</summary>
    private const string Icelake = Base
                                   + " dts acpi ss tm pbe art arch_perfmon pebs bts xtopology dtes64 ds_cpl vmx smx est tm2 sdbg xtpr pdcm dca "
                                   + "tsc_deadline_timer cpuid_fault epb cat_l3 invpcid_single intel_ppin ssbd mba ibrs ibpb stibp ibrs_enhanced tpr_shadow "
                                   + "flexpriority ept vpid ept_ad fsgsbase tsc_adjust bmi1 avx2 smep bmi2 erms invpcid cqm rdt_a avx512f avx512dq rdseed adx "
                                   + "smap avx512ifma clflushopt clwb intel_pt avx512cd sha_ni avx512bw avx512vl xsaveopt xsavec xgetbv1 xsaves cqm_llc "
                                   + "cqm_occup_llc cqm_mbm_total cqm_mbm_local split_lock_detect wbnoinvd dtherm ida arat pln pts vnmi avx512vbmi umip pku "
                                   + "ospke avx512_vbmi2 gfni vaes vpclmulqdq avx512_vnni avx512_bitalg tme avx512_vpopcntdq la57 rdpid fsrm md_clear pconfig "
                                   + "flush_l1d arch_capabilities";

    /// <summary>Intel Xeon Gold 6248R (Cascade Lake), TSX actif.</summary>
    private const string Cascade = Base
                                   + " dts acpi ss tm pbe art arch_perfmon pebs bts xtopology dtes64 ds_cpl vmx smx est tm2 sdbg xtpr pdcm dca "
                                   + "tsc_deadline_timer cpuid_fault epb cat_l3 cdp_l3 invpcid_single intel_ppin ssbd mba ibrs ibpb stibp ibrs_enhanced "
                                   + "tpr_shadow flexpriority ept vpid ept_ad fsgsbase tsc_adjust bmi1 hle avx2 smep bmi2 erms invpcid rtm cqm mpx rdt_a "
                                   + "avx512f avx512dq rdseed adx smap clflushopt clwb intel_pt avx512cd avx512bw avx512vl xsaveopt xsavec xgetbv1 xsaves "
                                   + "cqm_llc cqm_occup_llc cqm_mbm_total cqm_mbm_local dtherm ida arat pln pts pku ospke avx512_vnni md_clear flush_l1d "
                                   + "arch_capabilities";

    /// <summary>Intel Xeon E-2234 (Coffee Lake, not a Xeon Scalable).</summary>
    private const string CoffeeLake = Base
                                      + " dts acpi ss tm pbe art arch_perfmon pebs bts xtopology dtes64 ds_cpl vmx smx est tm2 sdbg xtpr pdcm "
                                      + "tsc_deadline_timer cpuid_fault epb invpcid_single ssbd ibrs ibpb stibp tpr_shadow flexpriority ept vpid ept_ad "
                                      + "fsgsbase tsc_adjust bmi1 avx2 smep bmi2 erms invpcid mpx rdseed adx smap clflushopt intel_pt xsaveopt xsavec "
                                      + "xgetbv1 xsaves dtherm ida arat pln pts hwp hwp_notify hwp_act_window hwp_epp md_clear flush_l1d arch_capabilities";

    /// <summary>QEMU CPU types listed by Proxmox VE 9 (capabilities/qemu/cpu), excerpt.</summary>
    private static readonly string[] _Pve9 =
    [
        "486", "Broadwell", "Cascadelake-Server", "Cascadelake-Server-noTSX", "EPYC", "EPYC-Genoa", "EPYC-IBPB", "EPYC-Milan", "EPYC-Rome", "Haswell", "host",
        "Icelake-Server", "Icelake-Server-noTSX", "kvm64", "max", "qemu64", "SapphireRapids", "Skylake-Server", "Skylake-Server-noTSX-IBRS", "x86-64-v2",
        "x86-64-v2-AES", "x86-64-v3", "x86-64-v4"
    ];

    private static CpuHostFacts Host(string node, string model, string? flags, IReadOnlyList<string>? types = null) => new(node, model, flags, types ?? _Pve9);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Choose_WhenAllHostsAreTheSameEpycGeneration_ShouldPickItsNamedModel", Choose_WhenAllHostsAreTheSameEpycGeneration_ShouldPickItsNamedModel),
            ("CpuTypeFor_WhenRequested_ShouldTakeBestOrAWorkingTypeOrHost", CpuTypeFor_WhenRequested_ShouldTakeBestOrAWorkingTypeOrHost),
            ("TypeOf_WhenConfigValue_ShouldReadTheType", TypeOf_WhenConfigValue_ShouldReadTheType),
            ("Better_WhenCurrentAndBest_ShouldSuggestOnlyAnUpgrade", Better_WhenCurrentAndBest_ShouldSuggestOnlyAnUpgrade),
            ("""Choose_WhenIntelAndAmdHostsAreMixed_ShouldPickTheHighestCommonLevel (Genoa, "AMD EPYC 9354P 32-Core Processor", "x86-64-v4")""", () => Choose_WhenIntelAndAmdHostsAreMixed_ShouldPickTheHighestCommonLevel(Genoa, "AMD EPYC 9354P 32-Core Processor", "x86-64-v4")),
            ("""Choose_WhenIntelAndAmdHostsAreMixed_ShouldPickTheHighestCommonLevel (Milan, "AMD EPYC 7313P 16-Core Processor", "x86-64-v3")""", () => Choose_WhenIntelAndAmdHostsAreMixed_ShouldPickTheHighestCommonLevel(Milan, "AMD EPYC 7313P 16-Core Processor", "x86-64-v3")),
            ("Choose_WhenAHostIsUnread_ShouldKeepTheProxmoxDefault", Choose_WhenAHostIsUnread_ShouldKeepTheProxmoxDefault),
            ("Choose_WhenANodeDoesNotAcceptTheModel_ShouldFallBack", Choose_WhenANodeDoesNotAcceptTheModel_ShouldFallBack),
            ("Choose_WhenGenoaHosts_ShouldPickEpycGenoaThenOfferX8664V4", Choose_WhenGenoaHosts_ShouldPickEpycGenoaThenOfferX8664V4),
            ("Choose_WhenCascadeLakeHosts_ShouldKeepTsxOnlyIfEveryHostHasIt", Choose_WhenCascadeLakeHosts_ShouldKeepTsxOnlyIfEveryHostHasIt),
            ("Choose_WhenEpycGenerationsAreMixed_ShouldPickTheOldestOne", Choose_WhenEpycGenerationsAreMixed_ShouldPickTheOldestOne),
            ("Choose_WhenIcelakeHostsRunWithoutTsx_ShouldPickTheNoTsxVariant", Choose_WhenIcelakeHostsRunWithoutTsx_ShouldPickTheNoTsxVariant),
            ("Choose_WhenACustomModelIsOnEveryNode_ShouldOfferItLast", Choose_WhenACustomModelIsOnEveryNode_ShouldOfferItLast),
            ("Choose_WhenNotAServerFamily_ShouldPickTheLevel", Choose_WhenNotAServerFamily_ShouldPickTheLevel),
            ("Choose_WhenNoHost_ShouldKeepTheProxmoxDefault", Choose_WhenNoHost_ShouldKeepTheProxmoxDefault),
            ("""WithType_WhenConfigValue_ShouldKeepTheOtherOptions (null, "x86-64-v3", "x86-64-v3")""", () => WithType_WhenConfigValue_ShouldKeepTheOtherOptions(null, "x86-64-v3", "x86-64-v3")),
            ("""WithType_WhenConfigValue_ShouldKeepTheOtherOptions ("x86-64-v2-AES", "x86-64-v3", "x86-64-v3")""", () => WithType_WhenConfigValue_ShouldKeepTheOtherOptions("x86-64-v2-AES", "x86-64-v3", "x86-64-v3")),
            ("""WithType_WhenConfigValue_ShouldKeepTheOtherOptions ("kvm64,flags=+aes;+pcid", "EPYC-Milan", "EPYC-Milan,flags=+aes;+pcid")""", () => WithType_WhenConfigValue_ShouldKeepTheOtherOptions("kvm64,flags=+aes;+pcid", "EPYC-Milan", "EPYC-Milan,flags=+aes;+pcid")),
            ("""WithType_WhenConfigValue_ShouldKeepTheOtherOptions ("cputype=kvm64,hidden=1", "x86-64-v4", "x86-64-v4,hidden=1")""", () => WithType_WhenConfigValue_ShouldKeepTheOtherOptions("cputype=kvm64,hidden=1", "x86-64-v4", "x86-64-v4,hidden=1")),
            ("""WithType_WhenConfigValue_ShouldKeepTheOtherOptions ("flags=+aes", "x86-64-v3", "x86-64-v3,flags=+aes")""", () => WithType_WhenConfigValue_ShouldKeepTheOtherOptions("flags=+aes", "x86-64-v3", "x86-64-v3,flags=+aes")),
            ("""AllowsVbs_WhenTypeGiven_ShouldBeTrueOnlyForHost ("host", true)""", () => AllowsVbs_WhenTypeGiven_ShouldBeTrueOnlyForHost("host", true)),
            ("""AllowsVbs_WhenTypeGiven_ShouldBeTrueOnlyForHost ("x86-64-v3", false)""", () => AllowsVbs_WhenTypeGiven_ShouldBeTrueOnlyForHost("x86-64-v3", false)),
            ("""AllowsVbs_WhenTypeGiven_ShouldBeTrueOnlyForHost ("kvm64", false)""", () => AllowsVbs_WhenTypeGiven_ShouldBeTrueOnlyForHost("kvm64", false)),
            ("""AllowsVbs_WhenTypeGiven_ShouldBeTrueOnlyForHost ("", false)""", () => AllowsVbs_WhenTypeGiven_ShouldBeTrueOnlyForHost("", false)),
            ("AllowsVbs_WhenTypeGiven_ShouldBeTrueOnlyForHost (null, false)", () => AllowsVbs_WhenTypeGiven_ShouldBeTrueOnlyForHost(null, false)));

        void Choose_WhenAllHostsAreTheSameEpycGeneration_ShouldPickItsNamedModel()
        {
            var choice = CpuTypeRules.Choose(
            [
                Host("pve1", "AMD EPYC 7313P 16-Core Processor", Milan), Host("pve2", "AMD EPYC 7313P 16-Core Processor", Milan),
                Host("pve3", "AMD EPYC 7443P 24-Core Processor", Milan)
            ]);

            Assert.Multiple(() =>
            {
                Assert.That(choice.Best, Is.EqualTo("EPYC-Milan"));
                Assert.That(choice.Hosts, Is.EqualTo(3));
                Assert.That(choice.Unread, Is.Null);
                Assert.That(choice.Choices, Is.EqualTo(new[] { "EPYC-Milan", "EPYC-Rome", "EPYC", "x86-64-v3", "x86-64-v2-AES", "x86-64-v2", "kvm64" }));
            });
        }

        void CpuTypeFor_WhenRequested_ShouldTakeBestOrAWorkingTypeOrHost()
        {
            var choice = new CpuChoiceDto { Best = "EPYC-Milan", Hosts = 3, Choices = ["EPYC-Milan", "x86-64-v3"] };

            Assert.Multiple(() =>
            {
                Assert.That(NewVmRules.CpuTypeFor(null, choice, out var none), Is.EqualTo("EPYC-Milan"));
                Assert.That(none, Is.Null);
                Assert.That(NewVmRules.CpuTypeFor("x86-64-v3", choice, out _), Is.EqualTo("x86-64-v3"));
                Assert.That(NewVmRules.CpuTypeFor("host", choice, out var host), Is.EqualTo("host"));
                Assert.That(host, Is.Null, "host : choix manuel accepté");
                NewVmRules.CpuTypeFor("x86-64-v4", choice, out var refusal);
                Assert.That(refusal, Does.Contain("x86-64-v4"), "un type qui ne marche pas partout est refusé");
            });
        }

        void TypeOf_WhenConfigValue_ShouldReadTheType()
        {
            var fautes = new List<string>();
            foreach (var (cpu, expected) in TypeOf_WhenConfigValue_ShouldReadTheTypeCases)
            {
                try { Check(cpu, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({cpu}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string? cpu, string expected)
            {
                Assert.That(CpuTypeRules.TypeOf(cpu), Is.EqualTo(expected));
            }
        }

        void Better_WhenCurrentAndBest_ShouldSuggestOnlyAnUpgrade()
        {
            var fautes = new List<string>();
            foreach (var (current, best, expected) in Better_WhenCurrentAndBest_ShouldSuggestOnlyAnUpgradeCases)
            {
                try { Check(current, best, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({current}, {best}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string current, string best, string? expected)
            {
                Assert.That(CpuTypeRules.Better(current, best), Is.EqualTo(expected));
            }
        }

        void Choose_WhenIntelAndAmdHostsAreMixed_ShouldPickTheHighestCommonLevel(string amdFlags, string amdModel, string expected)
        {
            var choice = CpuTypeRules.Choose(
            [
                Host("paris-1", amdModel, amdFlags), Host("paris-2", amdModel, amdFlags), Host("paris-3", "Intel(R) Xeon(R) Gold 6338 CPU @ 2.00GHz", Icelake)
            ]);

            Assert.Multiple(() =>
            {
                Assert.That(choice.Best, Is.EqualTo(expected));
                Assert.That(choice.Choices.Where(c => c.Contains("EPYC", StringComparison.Ordinal) || c.Contains("lake", StringComparison.Ordinal)), Is.Empty,
                    "pas de modèle nommé entre deux fabricants");
            });
        }

        void Choose_WhenAHostIsUnread_ShouldKeepTheProxmoxDefault()
        {
            var choice = CpuTypeRules.Choose([Host("pve1", "AMD EPYC 7313P 16-Core Processor", Milan), new CpuHostFacts("pve2", null, null, null)]);

            Assert.Multiple(() =>
            {
                Assert.That(choice.Best, Is.EqualTo(CpuTypeRules.Default));
                Assert.That(choice.Unread, Is.EqualTo("pve2"));
                Assert.That(choice.Hosts, Is.EqualTo(2));
                Assert.That(choice.Choices, Is.EqualTo(new[] { "x86-64-v2-AES", "x86-64-v2", "kvm64" }), "rien au-dessus : l'hôte non lu pourrait ne pas l'avoir");
            });
        }

        void Choose_WhenANodeDoesNotAcceptTheModel_ShouldFallBack()
        {
            string[] old = ["kvm64", "qemu64", "host", "EPYC", "EPYC-Rome", "x86-64-v2-AES"];
            var withoutMilan = CpuTypeRules.Choose([Host("pve1", "AMD EPYC 7313P 16-Core Processor", Milan), Host("pve2", "AMD EPYC 7313P 16-Core Processor", Milan, old)]);
            var unknownTypes = CpuTypeRules.Choose([Host("pve1", "AMD EPYC 7313P 16-Core Processor", Milan) with { Types = null }]);

            Assert.Multiple(() =>
            {
                Assert.That(withoutMilan.Best, Is.EqualTo("EPYC-Rome"), "EPYC-Milan absent d'un nœud");
                Assert.That(unknownTypes.Best, Is.EqualTo("x86-64-v3"), "types illisibles : niveaux seulement");
            });
        }

        void Choose_WhenGenoaHosts_ShouldPickEpycGenoaThenOfferX8664V4()
        {
            var choice = CpuTypeRules.Choose([Host("pve1", "AMD EPYC 9354P 32-Core Processor", Genoa), Host("pve2", "AMD EPYC 9354P 32-Core Processor", Genoa)]);

            Assert.Multiple(() =>
            {
                Assert.That(choice.Best, Is.EqualTo("EPYC-Genoa"));
                Assert.That(choice.Choices, Does.Contain("x86-64-v4"));
                Assert.That(choice.Choices, Does.Not.Contain(CpuTypeRules.Host), "host jamais choisi d'office ni proposé dans la liste");
            });
        }

        void Choose_WhenCascadeLakeHosts_ShouldKeepTsxOnlyIfEveryHostHasIt()
        {
            var alone = CpuTypeRules.Choose([Host("a", "Intel(R) Xeon(R) Gold 6248R CPU @ 3.00GHz", Cascade), Host("b", "Intel(R) Xeon(R) Gold 6248R CPU @ 3.00GHz", Cascade)]);
            var mixed = CpuTypeRules.Choose([Host("a", "Intel(R) Xeon(R) Gold 6248R CPU @ 3.00GHz", Cascade), Host("b", "Intel(R) Xeon(R) Gold 6338 CPU @ 2.00GHz", Icelake)]);

            Assert.Multiple(() =>
            {
                Assert.That(alone.Best, Is.EqualTo("Cascadelake-Server"));
                Assert.That(mixed.Best, Is.EqualTo("Cascadelake-Server-noTSX"), "Ice Lake sans TSX : la variante sans");
            });
        }

        void Choose_WhenEpycGenerationsAreMixed_ShouldPickTheOldestOne() =>
            Assert.That(CpuTypeRules.Choose(
                [
                    Host("pve1", "AMD EPYC 9354P 32-Core Processor", Genoa), Host("pve2", "AMD EPYC 9354P 32-Core Processor", Genoa),
                    Host("pve3", "AMD EPYC 7302P 16-Core Processor", Rome)
                ]).Best, Is.EqualTo("EPYC-Rome"));

        void Choose_WhenIcelakeHostsRunWithoutTsx_ShouldPickTheNoTsxVariant() =>
            Assert.That(CpuTypeRules.Choose(
                [
                    Host("lyon-1", "Intel(R) Xeon(R) Silver 4314 CPU @ 2.40GHz", Icelake), Host("lyon-2", "Intel(R) Xeon(R) Silver 4314 CPU @ 2.40GHz", Icelake)
                ]).Best, Is.EqualTo("Icelake-Server-noTSX"));

        void Choose_WhenACustomModelIsOnEveryNode_ShouldOfferItLast()
        {
            string[] types = [.. _Pve9, "custom-legacy"];
            var choice = CpuTypeRules.Choose([Host("pve1", "AMD EPYC 7313P 16-Core Processor", Milan, types), Host("pve2", "AMD EPYC 7313P 16-Core Processor", Milan, types)]);

            Assert.That(choice.Choices[^1], Is.EqualTo("custom-legacy"));
        }

        void Choose_WhenNotAServerFamily_ShouldPickTheLevel() =>
            Assert.That(CpuTypeRules.Choose([Host("pve1", "Intel(R) Xeon(R) E-2234 CPU @ 3.60GHz", CoffeeLake)]).Best, Is.EqualTo("x86-64-v3"));

        void Choose_WhenNoHost_ShouldKeepTheProxmoxDefault() =>
            Assert.That(CpuTypeRules.Choose([]).Best, Is.EqualTo(CpuTypeRules.Default));

        void WithType_WhenConfigValue_ShouldKeepTheOtherOptions(string? cpu, string type, string expected) =>
            Assert.That(CpuTypeRules.WithType(cpu, type), Is.EqualTo(expected));

        void AllowsVbs_WhenTypeGiven_ShouldBeTrueOnlyForHost(string? type, bool expected) =>
            Assert.That(CpuTypeRules.AllowsVbs(type), Is.EqualTo(expected));
    }

    private static readonly (string? cpu, string expected)[] TypeOf_WhenConfigValue_ShouldReadTheTypeCases =
    [
        (null, "kvm64"),
        ("", "kvm64"),
        ("x86-64-v2-AES", "x86-64-v2-AES"),
        ("host,flags=+aes", "host"),
        ("cputype=EPYC-Milan,hidden=1", "EPYC-Milan"),
        ("flags=+pcid,cputype=x86-64-v3", "x86-64-v3"),
    ];

    private static readonly (string current, string best, string? expected)[] Better_WhenCurrentAndBest_ShouldSuggestOnlyAnUpgradeCases =
    [
        ("kvm64", "x86-64-v3", "x86-64-v3"),
        ("x86-64-v2-AES", "x86-64-v4", "x86-64-v4"),
        ("x86-64-v3", "EPYC-Milan", "EPYC-Milan"),
        ("EPYC-Rome", "EPYC-Milan", "EPYC-Milan"),
        ("x86-64-v4", "x86-64-v3", null),
        ("EPYC-Milan", "EPYC-Milan", null),
        ("EPYC-Genoa", "x86-64-v4", null),
        ("host", "x86-64-v4", null),
        ("custom-legacy", "x86-64-v4", null),
        ("Haswell", "x86-64-v4", null),
    ];
}
