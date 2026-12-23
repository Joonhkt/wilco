namespace Wilco.FakePve;

/// <summary>
///     Processors of the fake hosts, in the real Proxmox VE 9 format: full /proc/cpuinfo flags in GET /nodes/{node}/status (cpuinfo)
///     and accepted CPU types (GET /nodes/{node}/capabilities/qemu/cpu). Presentable demo: Paris mixed (two EPYC Genoa and one Xeon Ice
///     Lake: x86-64-v4 in common), Lyon uniform on Xeon Ice Lake (Icelake-Server-noTSX), Metz uniform on EPYC Milan (EPYC-Milan); base set
///     of the tests: EPYC Milan everywhere.
/// </summary>
public sealed partial class FakePveState
{
    private const string MilanFlags =
        "fpu vme de pse tsc msr pae mce cx8 apic sep mtrr pge mca cmov pat pse36 clflush mmx fxsr sse sse2 ht syscall nx mmxext fxsr_opt pdpe1gb rdtscp lm "
        + "constant_tsc rep_good nopl nonstop_tsc cpuid extd_apicid aperfmperf rapl pni pclmulqdq monitor ssse3 fma cx16 pcid sse4_1 sse4_2 x2apic movbe popcnt "
        + "aes xsave avx f16c rdrand lahf_lm cmp_legacy svm extapic cr8_legacy abm sse4a misalignsse 3dnowprefetch osvw ibs skinit wdt tce topoext perfctr_core "
        + "perfctr_nb bpext perfctr_llc mwaitx cpb cat_l3 cdp_l3 invpcid_single hw_pstate ssbd mba ibrs ibpb stibp vmmcall fsgsbase bmi1 avx2 smep bmi2 erms "
        + "invpcid cqm rdt_a rdseed adx smap clflushopt clwb sha_ni xsaveopt xsavec xgetbv1 xsaves cqm_llc cqm_occup_llc cqm_mbm_total cqm_mbm_local clzero "
        + "irperf xsaveerptr rdpru wbnoinvd amd_ppin brs arat npt lbrv svm_lock nrip_save tsc_scale vmcb_clean flushbyasid decodeassists pausefilter "
        + "pfthreshold v_vmsave_vmload vgif v_spec_ctrl umip pku ospke vaes vpclmulqdq rdpid overflow_recov succor smca fsrm debug_swap";

    private const string GenoaFlags =
        "fpu vme de pse tsc msr pae mce cx8 apic sep mtrr pge mca cmov pat pse36 clflush mmx fxsr sse sse2 ht syscall nx mmxext fxsr_opt pdpe1gb rdtscp lm "
        + "constant_tsc rep_good amd_lbr_v2 nopl nonstop_tsc cpuid extd_apicid aperfmperf rapl pni pclmulqdq monitor ssse3 fma cx16 pcid sse4_1 sse4_2 x2apic "
        + "movbe popcnt aes xsave avx f16c rdrand lahf_lm cmp_legacy svm extapic cr8_legacy abm sse4a misalignsse 3dnowprefetch osvw ibs skinit wdt tce topoext "
        + "perfctr_core perfctr_nb bpext perfctr_llc mwaitx cpb cat_l3 cdp_l3 invpcid_single hw_pstate ssbd mba perfmon_v2 ibrs ibpb stibp ibrs_enhanced "
        + "vmmcall fsgsbase bmi1 avx2 smep bmi2 erms invpcid cqm rdt_a avx512f avx512dq rdseed adx smap avx512ifma clflushopt clwb avx512cd sha_ni avx512bw "
        + "avx512vl xsaveopt xsavec xgetbv1 xsaves cqm_llc cqm_occup_llc cqm_mbm_total cqm_mbm_local avx512_bf16 clzero irperf xsaveerptr rdpru wbnoinvd "
        + "amd_ppin cppc arat npt lbrv svm_lock nrip_save tsc_scale vmcb_clean flushbyasid decodeassists pausefilter pfthreshold avic v_vmsave_vmload vgif "
        + "x2avic v_spec_ctrl vnmi avx512vbmi umip pku ospke avx512_vbmi2 gfni vaes vpclmulqdq avx512_vnni avx512_bitalg avx512_vpopcntdq la57 rdpid "
        + "overflow_recov succor smca fsrm flush_l1d";

    private const string IcelakeFlags =
        "fpu vme de pse tsc msr pae mce cx8 apic sep mtrr pge mca cmov pat pse36 clflush dts acpi mmx fxsr sse sse2 ss ht tm pbe syscall nx pdpe1gb rdtscp lm "
        + "constant_tsc art arch_perfmon pebs bts rep_good nopl xtopology nonstop_tsc cpuid aperfmperf pni pclmulqdq dtes64 monitor ds_cpl vmx smx est tm2 ssse3 "
        + "sdbg fma cx16 xtpr pdcm pcid dca sse4_1 sse4_2 x2apic movbe popcnt tsc_deadline_timer aes xsave avx f16c rdrand lahf_lm abm 3dnowprefetch "
        + "cpuid_fault epb cat_l3 invpcid_single intel_ppin ssbd mba ibrs ibpb stibp ibrs_enhanced tpr_shadow flexpriority ept vpid ept_ad fsgsbase tsc_adjust "
        + "bmi1 avx2 smep bmi2 erms invpcid cqm rdt_a avx512f avx512dq rdseed adx smap avx512ifma clflushopt clwb intel_pt avx512cd sha_ni avx512bw avx512vl "
        + "xsaveopt xsavec xgetbv1 xsaves cqm_llc cqm_occup_llc cqm_mbm_total cqm_mbm_local split_lock_detect wbnoinvd dtherm ida arat pln pts vnmi "
        + "avx512vbmi umip pku ospke avx512_vbmi2 gfni vaes vpclmulqdq avx512_vnni avx512_bitalg tme avx512_vpopcntdq la57 rdpid fsrm md_clear pconfig "
        + "flush_l1d arch_capabilities";

    /// <summary>QEMU CPU types that Proxmox VE 9 lists (name, vendor; "default": that of the host), without custom models.</summary>
    private static readonly (string Name, string Vendor)[] _QemuCpuModels =
    [
        ("486", "GenuineIntel"), ("athlon", "AuthenticAMD"), ("Broadwell", "GenuineIntel"), ("Broadwell-IBRS", "GenuineIntel"),
        ("Broadwell-noTSX", "GenuineIntel"), ("Broadwell-noTSX-IBRS", "GenuineIntel"), ("Cascadelake-Server", "GenuineIntel"),
        ("Cascadelake-Server-noTSX", "GenuineIntel"), ("Cascadelake-Server-v2", "GenuineIntel"), ("Cascadelake-Server-v4", "GenuineIntel"),
        ("Cascadelake-Server-v5", "GenuineIntel"), ("Conroe", "GenuineIntel"), ("Cooperlake", "GenuineIntel"), ("Cooperlake-v2", "GenuineIntel"),
        ("core2duo", "GenuineIntel"), ("coreduo", "GenuineIntel"), ("EPYC", "AuthenticAMD"), ("EPYC-Genoa", "AuthenticAMD"), ("EPYC-IBPB", "AuthenticAMD"),
        ("EPYC-Milan", "AuthenticAMD"), ("EPYC-Milan-v2", "AuthenticAMD"), ("EPYC-Rome", "AuthenticAMD"), ("EPYC-Rome-v2", "AuthenticAMD"),
        ("EPYC-Rome-v3", "AuthenticAMD"), ("EPYC-Rome-v4", "AuthenticAMD"), ("EPYC-v3", "AuthenticAMD"), ("EPYC-v4", "AuthenticAMD"),
        ("GraniteRapids", "GenuineIntel"), ("Haswell", "GenuineIntel"), ("Haswell-IBRS", "GenuineIntel"), ("Haswell-noTSX", "GenuineIntel"),
        ("Haswell-noTSX-IBRS", "GenuineIntel"), ("host", "default"), ("Icelake-Client", "GenuineIntel"), ("Icelake-Client-noTSX", "GenuineIntel"),
        ("Icelake-Server", "GenuineIntel"), ("Icelake-Server-noTSX", "GenuineIntel"), ("Icelake-Server-v3", "GenuineIntel"),
        ("Icelake-Server-v4", "GenuineIntel"), ("Icelake-Server-v5", "GenuineIntel"), ("Icelake-Server-v6", "GenuineIntel"), ("IvyBridge", "GenuineIntel"),
        ("IvyBridge-IBRS", "GenuineIntel"), ("KnightsMill", "GenuineIntel"), ("kvm32", "default"), ("kvm64", "default"), ("max", "default"),
        ("Nehalem", "GenuineIntel"), ("Nehalem-IBRS", "GenuineIntel"), ("Opteron_G1", "AuthenticAMD"), ("Opteron_G2", "AuthenticAMD"),
        ("Opteron_G3", "AuthenticAMD"), ("Opteron_G4", "AuthenticAMD"), ("Opteron_G5", "AuthenticAMD"), ("Penryn", "GenuineIntel"),
        ("pentium", "GenuineIntel"), ("pentium2", "GenuineIntel"), ("pentium3", "GenuineIntel"), ("phenom", "AuthenticAMD"), ("qemu32", "default"),
        ("qemu64", "default"), ("SandyBridge", "GenuineIntel"), ("SandyBridge-IBRS", "GenuineIntel"), ("SapphireRapids", "GenuineIntel"),
        ("SapphireRapids-v2", "GenuineIntel"), ("Skylake-Client", "GenuineIntel"), ("Skylake-Client-IBRS", "GenuineIntel"),
        ("Skylake-Client-noTSX-IBRS", "GenuineIntel"), ("Skylake-Client-v4", "GenuineIntel"), ("Skylake-Server", "GenuineIntel"),
        ("Skylake-Server-IBRS", "GenuineIntel"), ("Skylake-Server-noTSX-IBRS", "GenuineIntel"), ("Skylake-Server-v4", "GenuineIntel"),
        ("Skylake-Server-v5", "GenuineIntel"), ("Westmere", "GenuineIntel"), ("Westmere-IBRS", "GenuineIntel"), ("x86-64-v2", "default"),
        ("x86-64-v2-AES", "default"), ("x86-64-v3", "default"), ("x86-64-v4", "default")
    ];

    /// <summary>GET /nodes/{node}/capabilities/qemu/cpu: [{ custom: 0, name, vendor }], like Proxmox (node off: 595).</summary>
    internal List<Dictionary<string, object?>> QemuCpuModels(string node)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            if (!_Nodes.First(n => n.Name == node).Online)
                throw new FakePveException(595, $"Connection refused (node '{node}' is offline)");
            return [.. _QemuCpuModels.Select(m => new Dictionary<string, object?> { ["custom"] = 0, ["name"] = m.Name, ["vendor"] = m.Vendor })];
        }
    }

    /// <summary>
    ///     Model, frequency and flags of the processor of node no. <paramref name="index" />: the last node of Paris (presentable demo) is a
    ///     Xeon Gold 6338 (32 cores, like the EPYC 9354P), left over from an old purchase.
    /// </summary>
    private (string Model, string Mhz, string Flags) Processor(int index, string model, string mhz)
    {
        if (Options.Showcase && Options.Seed == 1 && _Nodes.Count > 2 && index == _Nodes.Count - 1)
            return ("Intel(R) Xeon(R) Gold 6338 CPU @ 2.00GHz", "2000.000", IcelakeFlags);
        return (model, mhz, model.Contains("Xeon", StringComparison.Ordinal) ? IcelakeFlags
            : model.Contains("EPYC 9", StringComparison.Ordinal) ? GenoaFlags
            : MilanFlags);
    }
}
