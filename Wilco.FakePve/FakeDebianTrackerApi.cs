using System.Text.Json.Nodes;

namespace Wilco.FakePve;

/// <summary>
///     Fake Debian security tracker (demo and tests: never the real one): GET /debian-tracker/data/json in the real format (file from
///     security-tracker.debian.org captured on 24/10/2026, reduced to the packages of the simulated Debian 12 VMs). nginx: CVE-2023-44487 minor
///     ("no-dsa"), CVE-2025-53859 without a published fix; openssh: CVE-2026-106589 never affected ("0"). GET /debian-tracker/fix?on=1: the
///     fix for CVE-2025-53859 comes out (1.22.1-9+deb12u3), ?on=0 withdraws it; GET /debian-tracker/fail?on=1: the tracker no longer responds.
/// </summary>
public static class FakeDebianTrackerApi
{
    /// <summary>Version that fixes CVE-2025-53859 once the fix is out.</summary>
    public const string NginxFix = "1.22.1-9+deb12u3";

    private sealed class State
    {
        public volatile bool Fixed;
        public volatile bool Outage;
    }

    public static void Map(WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);
        var state = new State();
        app.MapGet("/debian-tracker/data/json", () => state.Outage
            ? Results.StatusCode(503)
            : Results.Text(Json(state.Fixed), "application/json"));
        app.MapGet("/debian-tracker/fix", (string? on) =>
        {
            state.Fixed = on == "1";
            return Results.Text(state.Fixed ? "Correctif paru" : "Correctif retiré", "text/plain; charset=utf-8");
        });
        app.MapGet("/debian-tracker/fail", (string? on) =>
        {
            state.Outage = on == "1";
            return Results.Text(state.Outage ? "Traqueur coupé" : "Traqueur rétabli", "text/plain; charset=utf-8");
        });
    }

    /// <summary>Tracker file (nginx and openssh packages), with the fix for CVE-2025-53859 out or not.</summary>
    public static string Json(bool nginxFixed)
    {
        static JsonObject Release(string status, string bookworm, string? security, string? fixedVersion, string urgency, string? nodsa = null, string? reason = null)
        {
            var repositories = new JsonObject { ["bookworm"] = bookworm };
            if (security is not null)
                repositories["bookworm-security"] = security;
            var release = new JsonObject { ["status"] = status, ["repositories"] = repositories };
            if (fixedVersion is not null)
                release["fixed_version"] = fixedVersion;
            release["urgency"] = urgency;
            if (nodsa is not null)
                release["nodsa"] = nodsa;
            if (reason is not null)
                release["nodsa_reason"] = reason;
            return release;
        }

        var nginx53859 = nginxFixed
            ? Release("resolved", "1.22.1-9+deb12u2", NginxFix, NginxFix, "not yet assigned")
            : Release("open", "1.22.1-9+deb12u2", null, null, "not yet assigned");
        var root = new JsonObject
        {
            ["nginx"] = new JsonObject
            {
                ["CVE-2023-44487"] = new JsonObject
                {
                    ["description"] = "The HTTP/2 protocol allows a denial of service (server resource consumption) because request cancellation can reset many streams quickly.",
                    ["scope"] = "remote",
                    ["releases"] = new JsonObject
                    {
                        ["bookworm"] = Release("open", "1.22.1-9+deb12u2", null, null, "not yet assigned", "Minor issue; can be fixed in a point release", "")
                    }
                },
                ["CVE-2025-53859"] = new JsonObject
                {
                    ["description"] = "NGINX Open Source and NGINX Plus have a vulnerability in the ngx_mail_smtp_module.",
                    ["scope"] = "remote",
                    ["releases"] = new JsonObject { ["bookworm"] = nginx53859 }
                }
            },
            ["openssh"] = new JsonObject
            {
                ["CVE-2026-106589"] = new JsonObject
                {
                    ["description"] = "In sshd in OpenSSH through 10.6, in certain environments such as QNX 6 and SCO OpenServer 5, sshd-session can unexpectedly have root privileges.",
                    ["scope"] = "local",
                    ["releases"] = new JsonObject { ["bookworm"] = Release("resolved", "1:9.2p1-2+deb12u7", "1:9.2p1-2+deb12u6", "0", "unimportant") }
                }
            }
        };
        return root.ToJsonString();
    }
}
