using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Wilco.FakePve;

/// <summary>
///     Helper-Scripts played for the demo and the tests: catalogue in the community-scripts format (PocketBase: "items",
///     "totalPages", expanded type), and the "helper-lxc" command of the SSH key, which creates the container as the script
///     would, in the real format (POST /nodes/{node}/lxc from the node's template, started), with a realistic output.
/// </summary>
public sealed partial class FakePveState
{
    /// <summary>Scripts of the fake catalogue: name, file, description, category, vCPU, RAM (MB), disk (GB), type (lxc, vm), removed.</summary>
    private static readonly (string Name, string Slug, string Description, string Category, int Cpu, int Ram, int Hdd, string Type, bool Deleted)[] _HelperScripts =
    [
        ("Uptime Kuma", "uptimekuma", "Uptime Kuma is a self-hosted monitoring tool for websites and services. It sends notifications.", "Monitoring & Analytics", 1, 1024, 4, "lxc", false),
        ("Grafana", "grafana", "Grafana is an open-source dashboards and visualization platform.", "Dashboards & Frontends", 1, 512, 2, "lxc", false),
        ("Zabbix", "zabbix", "Zabbix is an enterprise-class monitoring solution for networks and applications.", "Monitoring & Analytics", 2, 4096, 6, "lxc", false),
        ("Prometheus", "prometheus", "Prometheus is a systems monitoring and alerting toolkit built around metrics.", "Monitoring & Analytics", 1, 2048, 4, "lxc", false),
        ("Beszel", "beszel", "Beszel is a lightweight server monitoring hub with historical data.", "Monitoring & Analytics", 1, 512, 2, "lxc", false),
        ("Healthchecks", "healthchecks", "Healthchecks watches your cron jobs and scheduled tasks.", "Automation & Scheduling", 1, 1024, 2, "lxc", false),
        ("Vaultwarden", "vaultwarden", "Vaultwarden is a lightweight password manager server compatible with Bitwarden clients.", "Authentication & Security", 4, 6144, 20, "lxc", false),
        ("Home Assistant OS", "haos-vm", "Home Assistant OS as a virtual machine.", "IoT & Smart Home", 2, 4096, 32, "vm", false),
        ("Old Tool", "oldtool", "Removed from the catalog.", "Miscellaneous", 1, 512, 2, "lxc", true)
    ];

    /// <summary>
    ///     GET fake-helper-scripts: one page of the catalogue (not a Proxmox API endpoint: community-scripts played in the demo), type and categories
    ///     expanded as requested by "expand=type,categories".
    /// </summary>
    internal static Dictionary<string, object?> HelperScriptCatalog(int page, int perPage)
    {
        perPage = Math.Clamp(perPage, 1, 500);
        var pages = Math.Max(1, (int)Math.Ceiling(_HelperScripts.Length / (double)perPage));
        return new Dictionary<string, object?>
        {
            ["page"] = page, ["perPage"] = perPage, ["totalItems"] = _HelperScripts.Length, ["totalPages"] = pages,
            ["items"] = _HelperScripts.Skip((page - 1) * perPage).Take(perPage).Select(s => new Dictionary<string, object?>
            {
                ["id"] = s.Slug.PadRight(15, '0'), ["slug"] = s.Slug, ["name"] = s.Name, ["description"] = s.Description, ["is_deleted"] = s.Deleted,
                ["is_disabled"] = false, ["is_dev"] = false, ["script_updated"] = "2026-10-18 00:00:00.000Z", ["type"] = s.Type == "lxc" ? "nm9bra8mzye2scg" : "vmtype000000000",
                ["categories"] = new[] { CategoryId(s.Category) },
                ["expand"] = new Dictionary<string, object?>
                {
                    ["type"] = new Dictionary<string, object?> { ["id"] = "x", ["type"] = s.Type },
                    ["categories"] = new[] { new Dictionary<string, object?> { ["id"] = CategoryId(s.Category), ["name"] = s.Category } }
                },
                ["install_methods"] = new[]
                {
                    new Dictionary<string, object?>
                    {
                        ["type"] = "default", ["script"] = null,
                        ["resources"] = new Dictionary<string, object?> { ["cpu"] = s.Cpu, ["ram"] = s.Ram, ["hdd"] = s.Hdd, ["os"] = "Debian", ["version"] = "13" }
                    }
                }
            }).ToList()
        };
    }

    /// <summary>PocketBase identifier of a category ("scriptcat00009"), stable from its name.</summary>
    private static string CategoryId(string name) =>
        $"scriptcat{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(name)))[..6]}";

    /// <summary>
    ///     "helper-lxc script:n°:nom:vcpu:ram:disque:stockage:stockage-modèle:pont:ip/longueur:passerelle:minutes", checked like the node
    ///     script: container created from the template of the template storage, started, with the script output and its version.
    /// </summary>
    private (int Exit, List<string> Output) HelperScriptRun(string node, string argument)
    {
        if (!HelperArgumentRegex().IsMatch(argument))
            return (2, [$"commande refusée : helper-lxc {argument}"]);
        var v = argument.Split(':');
        var (script, vmId, host, cpu, ram, disk, store, templates, bridge, net, gw) = (v[0], int.Parse(v[1], CultureInfo.InvariantCulture), v[2], v[3], v[4], v[5], v[6], v[7], v[8], v[9], v[10]);
        var sha = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(script)))[..12];
        var output = new List<string> { $"script-sha={sha}", $"  Using Default Settings on node {node}", $"  Container ID: {vmId}", $"  Hostname: {host}",
            $"  CPU Cores: {cpu}", $"  RAM Size: {ram} MiB", $"  Disk Size: {disk} GB", $"  Bridge: {bridge}", $"  IPv4: {net} (gateway {gw})" };
        string template;
        lock (_Lock)
        {
            if (_Guests.Any(g => g.VmId == vmId))
                return (3, [$"script-sha={sha}", $"n° {vmId} déjà pris dans le cluster"]);
            template = _Isos.FirstOrDefault(i => i.Content == "vztmpl" && i.Storage == templates && i.IsOn(node))?.VolId
                       ?? _Isos.FirstOrDefault(i => i.Content == "vztmpl" && i.IsOn(node) && _Storages.Any(s => s.Id == i.Storage && s.IsOn(node)))?.VolId
                       ?? "";
        }

        if (template.Length == 0)
            return (1, [.. output, $"  No template found on {templates}"]);
        try
        {
            CreateContainer(node, vmId, new Dictionary<string, string>
            {
                ["ostemplate"] = template, ["hostname"] = host, ["cores"] = cpu, ["memory"] = ram, ["rootfs"] = $"{store}:{disk}",
                ["net0"] = $"name=eth0,bridge={bridge},ip={net},gw={gw}", ["unprivileged"] = "1", ["features"] = "nesting=1", ["tags"] = "community-script", ["start"] = "1"
            });
        }
        catch (FakePveException ex)
        {
            return (1, [.. output, $"  pct create failed: {ex.Message}"]);
        }

        output.AddRange([$"  Created LXC Container {vmId}", "  Started LXC Container", "  Setting up Container OS", "  Updating Container OS",
            $"  Installed {script}", $"  {script} setup has been successfully initialized!", $"helper={vmId}"]);
        return (0, output);
    }

    [GeneratedRegex(@"^[a-z0-9][a-z0-9-]{0,62}:[1-9][0-9]{2,8}:[A-Za-z0-9][A-Za-z0-9.-]{0,62}:[1-9][0-9]{0,2}:[1-9][0-9]{2,6}:[1-9][0-9]{0,4}:[A-Za-z][A-Za-z0-9_.-]{0,62}:[A-Za-z][A-Za-z0-9_.-]{0,62}:[A-Za-z0-9][A-Za-z0-9_.-]{0,14}:[0-9.]{7,15}/[0-9]{1,2}:[0-9.]{7,15}:[1-9][0-9]{0,2}$", RegexOptions.CultureInvariant)]
    private static partial Regex HelperArgumentRegex();
}
