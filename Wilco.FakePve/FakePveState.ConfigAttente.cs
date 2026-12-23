using System.Globalization;

namespace Wilco.FakePve;

/// <summary>
///     Pending config changes (GET …/pending, in the Proxmox format): a few VMs of the demo have some (memory, CPU type, removed
///     network card); "revert" (PUT …/config) cancels them, a start or a restart (reboot, not reset) applies them.
/// </summary>
public sealed partial class FakePveState
{
    // Demo VMs (showcase) waiting for a reboot; without them, two running VMs picked from the seed.
    private static readonly string[] _PendingDemo = ["acme-db-01", "boreal-app-01", "backup-srv", "cd-recette-2"];

    /// <summary>
    ///     Like Proxmox: one row per configuration key (value), the value at the next reboot (pending) or the deletion
    ///     (delete=1); an added key only has pending.
    /// </summary>
    internal List<Dictionary<string, object?>> PendingConfig(FakeGuest g)
    {
        lock (_Lock)
        {
            Tick();
            var rows = new List<Dictionary<string, object?>>();
            foreach (var key in g.Config.Keys.Union(g.Pending.Keys).Order(StringComparer.Ordinal))
            {
                var row = new Dictionary<string, object?> { ["key"] = key };
                if (g.Config.TryGetValue(key, out var value))
                    row["value"] = value;
                if (g.Pending.TryGetValue(key, out var pending))
                {
                    if (pending is null)
                        row["delete"] = 1;
                    else
                        row["pending"] = pending;
                }

                rows.Add(row);
            }

            return rows;
        }
    }

    /// <summary>Pending changes applied (start, restart); called under the lock.</summary>
    private static void ApplyPending(FakeGuest g)
    {
        foreach (var (key, value) in g.Pending)
        {
            if (value is null)
                g.Config.Remove(key);
            else
                g.Config[key] = value;
        }

        g.Pending.Clear();
    }

    private void SeedPendingConfig()
    {
        if (!Options.Showcase)
            return;
        var running = _Guests.Where(g => g is { Type: "qemu", Template: false, Status: "running" }).ToList();
        var chosen = running.Where(g => _PendingDemo.Contains(g.Name, StringComparer.Ordinal)).ToList();
        if (chosen.Count == 0)
            chosen = running.Where(g => g.VmId % 9 == 4).Take(2).ToList();
        foreach (var g in chosen)
        {
            var memory = long.TryParse(g.Config.GetValueOrDefault("memory"), CultureInfo.InvariantCulture, out var mb) ? mb : 4096;
            g.Pending["memory"] = (memory * 2).ToString(CultureInfo.InvariantCulture);
            if (g != chosen[0])
                continue;
            // The first one: also the CPU type and a second removed network card (3 changes).
            g.Pending["cpu"] = "x86-64-v2-AES";
            if (!g.Config.ContainsKey("cpu"))
                g.Config["cpu"] = "host";
            if (!g.Config.ContainsKey("net1"))
                g.Config["net1"] = string.Create(CultureInfo.InvariantCulture, $"virtio=BC:24:11:{Options.Seed:X2}:{g.VmId % 256:X2}:02,bridge=vmbr1,tag=20");
            g.Pending["net1"] = null;
        }
    }
}
