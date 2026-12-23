using System.Globalization;

namespace Wilco.FakePve;

/// <summary>
///     Named services and links: rows added to "listen", in the real format ("title=", "db=",
///     "conn=" from ss, "pgconn=" from ps, "docker=" from docker ps, "env=" of only the variables that name a database). Stable topology,
///     derived from the services of each VM (see Ss): a website (number multiple of 3) calls a Tomcat application (number % 7 = 3), which uses a
///     PostgreSQL database (number % 5 = 2, databases "crm" and "rh") and a Redis (number % 8 = 1); a Docker VM (number % 5 = 4) carries the
///     "guacamole" project (guacamole, guacd, postgres), called by Wilco (172.21.3.2) and which opens the remote desktop of a Windows VM.
/// </summary>
public sealed partial class FakePveState
{
    /// <summary>Wilco address as seen by the demo VMs, also returned by "client-ip" (named "wilco" in the links).</summary>
    public const string WilcoAddress = "172.21.3.2";

    /// <summary>Rows for a Linux VM or a container (called under the lock).</summary>
    private List<string> ProbeLines(FakeGuest g)
    {
        var lines = new List<string>();
        // New VM: nothing installed, no link; it is nobody's server.
        if (g.Fresh)
            return lines;
        var ip = FakeIp(g);
        var linux = _Guests.Where(x => x.Status == "running" && !x.Template && !x.Fresh && !IsWindows(x)).OrderBy(x => x.VmId).ToList();
        FakeGuest? First(Func<int, bool> role) => linux.FirstOrDefault(x => x.VmId != g.VmId && role(x.VmId));
        var app = First(IsApp);
        var db = First(IsDb);
        var cache = First(IsCache);
        var windows = _Guests.Where(x => x.Status == "running" && !x.Template && IsWindows(x)).OrderBy(x => x.VmId).FirstOrDefault();
        var port = 40000 + g.VmId % 1000 * 7;

        string Out(string peer, int peerPort, string program) =>
            $"conn=0      0      {ip}:{port++}    {peer}:{peerPort.ToString(CultureInfo.InvariantCulture)}    users:((\"{program}\",pid=1204,fd=12))";
        string In(int localPort, string peer, string program) =>
            $"conn=0      0      {ip}:{localPort.ToString(CultureInfo.InvariantCulture)}    {peer}:{port++}    users:((\"{program}\",pid=990,fd=9))";

        if (g.VmId % 3 == 0)
        {
            lines.Add("title=80 Welcome to nginx!");
            lines.Add("title=443 Intranet");
            if (app is not null)
                lines.Add(Out(FakeIp(app), 8080, "nginx"));
        }

        if (IsApp(g.VmId))
        {
            lines.Add("title=8080 Apache Tomcat/10.1.30");
            if (db is not null)
                lines.Add(Out(FakeIp(db), 5432, "java"));
            if (cache is not null)
                lines.Add(Out(FakeIp(cache), 6379, "java"));
        }

        if (IsDb(g.VmId))
        {
            lines.AddRange(["db=pg postgres", "db=pg crm", "db=pg rh"]);
            foreach (var client in linux.Where(x => IsApp(x.VmId)).Take(2))
            {
                var clientIp = FakeIp(client);
                lines.Add(In(5432, clientIp, "postgres"));
                lines.Add($"pgconn=postgres: crm_app crm {clientIp}({port}) idle");
            }
        }

        if (g.VmId % 5 == 4)
        {
            lines.Add("title=8080 Apache Guacamole");
            lines.Add("docker=guacamole|guacamole/guacamole:1.5.5|0.0.0.0:8080->8080/tcp, :::8080->8080/tcp|guacamole|guacamole|guacd:service_started:false,postgres:service_healthy:false");
            lines.Add("docker=guacd|guacamole/guacd:1.5.5|4822/tcp|guacamole|guacd|");
            lines.Add("docker=postgres|postgres:16|5432/tcp|guacamole|postgres|");
            lines.Add("env=postgres POSTGRES_DB=guacamole_db");
            lines.Add(In(8080, WilcoAddress, "docker-proxy"));
            if (windows is not null)
                lines.Add(Out(FakeIp(windows), 3389, "guacd"));
        }

        return lines;
    }

    /// <summary>Established connections of a Windows VM (netstat -ano): the remote desktop opened by the Guacamole gateway.</summary>
    private IEnumerable<string> WindowsConnections(FakeGuest g)
    {
        var ip = FakeIp(g);
        var gateway = _Guests.Where(x => x.Status == "running" && !x.Template && x.VmId % 5 == 4 && !IsWindows(x)).OrderBy(x => x.VmId).FirstOrDefault();
        if (gateway is not null)
            yield return $"  TCP    {ip}:3389         {FakeIp(gateway)}:50122       ESTABLISHED     1168";
    }

    private static bool IsWindows(FakeGuest g) => (g.Config.GetValueOrDefault("ostype") ?? "").StartsWith("win", StringComparison.Ordinal);

    private static bool IsApp(int vmId) => vmId % 7 == 3;

    private static bool IsDb(int vmId) => vmId % 5 == 2;

    private static bool IsCache(int vmId) => vmId % 8 == 1;
}
