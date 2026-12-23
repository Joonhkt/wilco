namespace Entities.Validation;

/// <summary>
///     Macros of the Proxmox VE firewall (PVE::Firewall, without custom macros): fallback list when cluster/firewall/macros cannot be
///     read (the list read on the targeted Proxmox is used first), for the window of a rule and the input check.
/// </summary>
public static class FirewallMacros
{
    public static readonly IReadOnlyList<string> Names =
    [
        "Amanda", "Auth", "BGP", "BitTorrent", "BitTorrent32", "CVS", "Ceph", "Citrix", "DAAP", "DCC", "DHCPfwd", "DHCPv6", "DNS", "Distcc",
        "FTP", "Finger", "GNUnet", "GRE", "Git", "HKP", "HTTP", "HTTPS", "ICPV2", "ICQ", "IMAP", "IMAPS", "IPIP", "IPsec", "IPsecah",
        "IPsecnat", "IRC", "Jetdirect", "L2TP", "LDAP", "LDAPS", "MDNS", "MSNP", "MSSQL", "Mail", "Munin", "MySQL", "NNTP", "NNTPS", "NTP",
        "NeighborDiscovery", "OSPF", "OpenVPN", "PCA", "PMG", "POP3", "POP3S", "PPtP", "Ping", "PostgreSQL", "Printer", "RDP", "RIP", "RNDC",
        "Razor", "Rdate", "Rsync", "SANE", "SMB", "SMBswat", "SMTP", "SMTPS", "SNMP", "SPAMD", "SPICEproxy", "SSH", "SVN", "SixXS", "Squid",
        "Submission", "Syslog", "TFTP", "Telnet", "Telnets", "Time", "Trcrt", "VNC", "VNCL", "Web", "Webcache", "Webmin", "Whois"
    ];

    /// <summary>Check of a typed macro (Proxmox case).</summary>
    public static readonly IReadOnlySet<string> All = Names.ToHashSet(StringComparer.Ordinal);

    /// <summary>
    ///     Destination TCP ports of each macro of Proxmox VE 9.2 (table of PVE::Firewall, taken from a node), in the format of a rule
    ///     ("80,443", "6800:7300"): the links are TCP connections. A missing macro opens no TCP port (Ping, NTP, GRE…) or is
    ///     unknown (macro specific to the datacenter); an entry limited to a source port (DHCPfwd) does not count.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> TcpPorts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["Amanda"] = "10080", ["Auth"] = "113", ["BGP"] = "179", ["BitTorrent"] = "6881:6889", ["BitTorrent32"] = "6881:6999",
        ["Ceph"] = "6789,3300,6800:7300", ["Citrix"] = "1494,2598", ["CVS"] = "2401", ["DAAP"] = "3689", ["DCC"] = "6277", ["Distcc"] = "3632",
        ["DNS"] = "53", ["Finger"] = "79", ["FTP"] = "21", ["Git"] = "9418", ["GNUnet"] = "2086,1080", ["HKP"] = "11371", ["HTTP"] = "80",
        ["HTTPS"] = "443", ["ICQ"] = "5190", ["IMAP"] = "143", ["IMAPS"] = "993", ["IRC"] = "6667", ["Jetdirect"] = "9100", ["LDAP"] = "389",
        ["LDAPS"] = "636", ["Mail"] = "25,465,587", ["MSNP"] = "1863", ["MSSQL"] = "1433", ["Munin"] = "4949", ["MySQL"] = "3306", ["NNTP"] = "119",
        ["NNTPS"] = "563", ["PCA"] = "5631", ["PMG"] = "8006", ["POP3"] = "110", ["POP3S"] = "995", ["PostgreSQL"] = "5432", ["PPtP"] = "1723",
        ["Printer"] = "515", ["Razor"] = "2703", ["Rdate"] = "37", ["RDP"] = "3389", ["RNDC"] = "953", ["Rsync"] = "873", ["SANE"] = "6566",
        ["SixXS"] = "3874", ["SMB"] = "135,139,445", ["SMBswat"] = "901", ["SMTP"] = "25", ["SMTPS"] = "465", ["SNMP"] = "161", ["SPAMD"] = "783",
        ["SPICEproxy"] = "3128", ["Squid"] = "3128", ["SSH"] = "22", ["Submission"] = "587", ["SVN"] = "3690", ["Syslog"] = "514", ["Telnet"] = "23",
        ["Telnets"] = "992", ["Time"] = "37", ["VNC"] = "5900:5999", ["VNCL"] = "5500", ["Web"] = "80,443", ["Webcache"] = "8080",
        ["Webmin"] = "10000", ["Whois"] = "43"
    };
}
