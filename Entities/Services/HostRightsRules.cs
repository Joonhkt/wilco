using System.Globalization;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     "Check rights" of a host (anything that acts as a host): rights required by each function of the application, compared with what
///     was read (token on /nodes/&lt;nœud&gt;, maintenance key, Docker probe, diagnosis of a PBS). Pure core, tested; the returned commands
///     never contain a secret.
/// </summary>
public static class HostRightsRules
{
    /// <summary>Functions of a node: token privileges on /nodes/&lt;nœud&gt;, and on / for maintenance (cluster options).</summary>
    public static readonly IReadOnlyList<(HostRightFunction Function, string[] OnNode, string[] OnRoot)> NodeCatalog =
    [
        (HostRightFunction.NodeStatus, ["Sys.Audit"], []),
        (HostRightFunction.NodeDisks, ["Sys.Audit"], []),
        (HostRightFunction.NodeNetwork, ["Sys.Audit"], []),
        (HostRightFunction.NodeLogs, ["Sys.Syslog"], []),
        (HostRightFunction.NodeUpdates, ["Sys.Modify", "Sys.Console"], []),
        (HostRightFunction.NodeShell, ["Sys.Console"], []),
        (HostRightFunction.NodeReboot, ["Sys.PowerMgmt"], []),
        (HostRightFunction.NodeMaintenance, ["Sys.Audit"], ["Sys.Modify"])
    ];

    /// <summary>
    ///     Node: each function of the catalog from the privileges read (null: unreadable path, functions "Not checked"), then the maintenance
    ///     key (created, host retained, accepted, limited to the script, script up to date). The catch-up command targets the role of the token
    ///     read in <paramref name="acl" /> ("Wilco-2" created by the automatic token), "&lt;rôle&gt;" if the ACL is unreadable: never another
    ///     role.
    /// </summary>
    public static HostRightsDto Node(string tokenId, string node, IReadOnlySet<string>? onNode, IReadOnlySet<string>? onRoot, NodeKeyProbe key,
        DateTimeOffset checkedAt, IReadOnlyList<PveAclEntry>? acl = null)
    {
        ArgumentNullException.ThrowIfNull(key);
        var role = PveTokenRights.CommandRole(acl, tokenId);
        // Built-in Proxmox role only (PVEAuditor…): never modified, the wilco role is created alongside.
        var builtIn = PveTokenRights.HoldsOnlyBuiltInRoles(acl, tokenId);
        var nodePath = "/nodes/" + node;
        var checks = new List<HostRightCheckDto>();
        foreach (var (function, needNode, needRoot) in NodeCatalog)
        {
            if (onNode is null || (needRoot.Length > 0 && onRoot is null))
            {
                checks.Add(new HostRightCheckDto { Function = function, Family = HostRightFamily.Token, State = TokenRightState.Unverified });
                continue;
            }

            var missingNode = needNode.Where(p => !onNode.Contains(p)).ToList();
            var missingRoot = needRoot.Where(p => !onRoot!.Contains(p)).ToList();
            var missing = missingNode.Concat(missingRoot).ToList();
            checks.Add(new HostRightCheckDto
            {
                Function = function, Family = HostRightFamily.Token, State = missing.Count == 0 ? TokenRightState.Granted : TokenRightState.Missing,
                Missing = missing, Path = missingNode.Count > 0 ? nodePath : missingRoot.Count > 0 ? "/" : null,
                Fix = missing.Count == 0 ? [] : builtIn ? NewRole(tokenId, missing) : [AddPrivileges(role, missing)]
            });
        }

        checks.AddRange(Key(key));
        return new HostRightsDto
        {
            Kind = HostRightsKind.Node, Subject = tokenId, CheckedAt = checkedAt, Checks = checks, CheckCommand = PveTokenRights.CheckCommand(tokenId, nodePath)
        };
    }

    /// <summary>The token only holds a built-in role: wilco role created with the missing privileges, given to the user and the token on /.</summary>
    private static IReadOnlyList<string> NewRole(string tokenId, IEnumerable<string> privileges) =>
        !TokenCommands.IsSafeTokenId(tokenId)
            ? [TokenCommands.Refused]
            :
            [
                $"pveum role add {TokenCommands.PveRole} --privs \"{string.Join(',', privileges.Distinct(StringComparer.Ordinal))}\"",
                $"pveum acl modify / --users {TokenCommands.UserOf(tokenId)} --roles {TokenCommands.PveRole}",
                $"pveum acl modify / --tokens '{tokenId}' --roles {TokenCommands.PveRole}"
            ];

    /// <summary>Adds the missing privileges to the token's role (set on /, it applies to every node).</summary>
    public static string AddPrivileges(string role, IEnumerable<string> privileges) =>
        $"pveum role modify {role} --append 1 --privs \"{string.Join(',', privileges.Distinct(StringComparer.Ordinal))}\"";

    private static IEnumerable<HostRightCheckDto> Key(NodeKeyProbe key)
    {
        HostRightCheckDto row(HostRightFunction f, TokenRightState s, string? missing = null, bool fix = false) => new()
        {
            Function = f, Family = HostRightFamily.MaintenanceKey, State = s, Missing = missing is null ? [] : [missing],
            Fix = fix && key.InstallCommand is { } install ? [install] : []
        };

        if (!key.HasKey)
        {
            yield return row(HostRightFunction.KeyCreated, TokenRightState.Missing, "ssh-key");
            yield break;
        }

        yield return row(HostRightFunction.KeyCreated, TokenRightState.Granted);
        // Without a retained fingerprint, nothing is tried from here (the first connection, which retains it, remains the "Test" action of Settings).
        if (!key.Pinned)
        {
            yield return row(HostRightFunction.KeyHostPinned, TokenRightState.Missing, "known_hosts", fix: true);
            yield break;
        }

        yield return row(HostRightFunction.KeyHostPinned, TokenRightState.Granted);
        if (key.Accepted is not true)
        {
            yield return row(HostRightFunction.KeyAccepted, key.Accepted is null ? TokenRightState.Unverified : TokenRightState.Missing, "authorized_keys", fix: true);
            yield break;
        }

        yield return row(HostRightFunction.KeyAccepted, TokenRightState.Granted);
        // The script answered "check": the key only runs it ("restrict,pty,command=" of the install command).
        if (key.ScriptVersion is not { } version)
        {
            yield return row(HostRightFunction.KeyRestricted, TokenRightState.Missing, "restrict,pty,command=", fix: true);
            yield break;
        }

        yield return row(HostRightFunction.KeyRestricted, TokenRightState.Granted);
        var seen = "v" + NodeScriptVersion.Text(version) + " → v" + NodeSshRules.ScriptVersionText;
        yield return NodeSshRules.ScriptState(version) switch
        {
            NodeSshScriptState.Current => row(HostRightFunction.KeyScript, TokenRightState.Granted),
            NodeSshScriptState.Reinstall => row(HostRightFunction.KeyScript, TokenRightState.Missing, seen, fix: true),
            _ => row(HostRightFunction.KeyScript, TokenRightState.Partial, seen)
        };
    }

    /// <summary>Known lines of the Docker probe; an output without "user=": the probe did not answer.</summary>
    public static DockerRightsProbe ParseDocker(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        var values = output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Split('=', 2))
            .Where(p => p.Length == 2)
            .GroupBy(p => p[0], StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Last()[1], StringComparer.Ordinal);
        bool ok(string k) => values.GetValueOrDefault(k) is "ok" or "yes";
        return new DockerRightsProbe
        {
            Reached = values.ContainsKey("user"), Socket = ok("socket"), Compose = ok("compose"), Buildx = ok("buildx"),
            StacksDir = values.GetValueOrDefault("dir") is "rw" or "ro" ? values["dir"] : "none", Registry = ok("registry")
        };
    }

    /// <summary>
    ///     Docker host (SSH, account without sudo): connection, docker group, then each function according to what it requires (socket, compose
    ///     plugin, buildx, stacks folder writable); the registry only appears if it has credentials (only their presence is read).
    /// </summary>
    public static HostRightsDto Docker(string user, string address, int port, string stacksDir, string publicKey, DockerRightsProbe probe, DateTimeOffset checkedAt)
    {
        ArgumentNullException.ThrowIfNull(probe);
        var login = user.Trim();
        var subject = $"{login}@{address}:{port.ToString(CultureInfo.InvariantCulture)}";
        string[] reach = publicKey.Length > 0 ? [DockerCommands.KeyCommand(login, publicKey)] : [];
        var checks = new List<HostRightCheckDto>
        {
            new()
            {
                Function = HostRightFunction.DockerReach, Family = HostRightFamily.Access, State = probe.Reached ? TokenRightState.Granted : TokenRightState.Missing,
                Missing = probe.Reached ? [] : ["SSH"], Path = subject, Fix = probe.Reached ? [] : reach
            }
        };
        HostRightCheckDto fn(HostRightFunction f, HostRightFamily family, params (bool Ok, string What, string? Path, string Fix)[] needs)
        {
            if (!probe.Reached)
                return new HostRightCheckDto { Function = f, Family = family, State = TokenRightState.Unverified };
            var lacking = needs.Where(n => !n.Ok).ToList();
            return new HostRightCheckDto
            {
                Function = f, Family = family, State = lacking.Count == 0 ? TokenRightState.Granted : TokenRightState.Missing, Missing = lacking.Select(n => n.What).ToList(),
                Path = lacking.Select(n => n.Path).FirstOrDefault(p => p is not null), Fix = lacking.Select(n => n.Fix).ToList()
            };
        }

        var socket = (probe.Socket, "docker", (string?)null, $"sudo usermod -aG docker {login}");
        var compose = (probe.Compose, "docker compose", (string?)null, "sudo apt-get install -y docker-compose-plugin");
        var buildx = (probe.Buildx, "docker buildx", (string?)null, "sudo apt-get install -y docker-buildx-plugin");
        var dir = DockerCommands.Quote(stacksDir);
        var writable = (probe.StacksDir == "rw", DirLack(probe.StacksDir), (string?)stacksDir,
            probe.StacksDir == "none" ? $"sudo mkdir -p {dir} && sudo chown {login} {dir}" : $"sudo chown -R {login} {dir}");
        checks.Add(fn(HostRightFunction.DockerGroup, HostRightFamily.Access, socket));
        checks.Add(fn(HostRightFunction.DockerList, HostRightFamily.Docker, socket));
        checks.Add(fn(HostRightFunction.DockerLogs, HostRightFamily.Docker, socket));
        checks.Add(fn(HostRightFunction.DockerExec, HostRightFamily.Docker, socket));
        checks.Add(fn(HostRightFunction.DockerActions, HostRightFamily.Docker, socket, compose));
        checks.Add(fn(HostRightFunction.DockerCompose, HostRightFamily.Docker, socket, compose));
        checks.Add(fn(HostRightFunction.DockerStacksDir, HostRightFamily.Docker, writable));
        checks.Add(fn(HostRightFunction.DockerUpdates, HostRightFamily.Docker, socket, buildx));
        if (probe.Registry)
            checks.Add(fn(HostRightFunction.DockerRegistry, HostRightFamily.Docker));
        return new HostRightsDto { Kind = HostRightsKind.Docker, Subject = subject, CheckedAt = checkedAt, Checks = checks, CheckCommand = $"id {login}" };

        static string DirLack(string state) => state == "none" ? "mkdir" : "chmod u+w";
    }

    /// <summary>PBS: the lines of its diagnosis (labels translated by the API), optional ones in orange, commands of the diagnosis.</summary>
    public static HostRightsDto Pbs(PbsAccessDto access, DateTimeOffset checkedAt)
    {
        ArgumentNullException.ThrowIfNull(access);
        var fixes = access.FixCommands;
        return new HostRightsDto
        {
            Kind = HostRightsKind.Pbs, Subject = access.TokenId, CheckedAt = checkedAt, CheckCommand = access.CheckCommand is { Length: > 0 } check ? check : null,
            Checks = access.Checks.Select(c => new HostRightCheckDto
            {
                Function = HostRightFunction.Pbs, Family = HostRightFamily.Datastores, Label = c.Function,
                State = !access.PermissionsRead ? TokenRightState.Unverified : c.Granted ? TokenRightState.Granted : c.Optional ? TokenRightState.Partial : TokenRightState.Missing,
                Missing = c.Granted ? [] : [c.Privilege], Path = c.Granted ? null : c.Path, Fix = c.Granted || c.Optional ? [] : fixes
            }).ToList()
        };
    }

    /// <summary>
    ///     Rights probe of a Docker host, read-only: account and groups, "docker info" without sudo, compose and buildx plugins, stacks folder
    ///     (write), presence of registry credentials (never their content).
    /// </summary>
    public static DockerCommand DockerProbe(string stacksDir) =>
        new(DockerVerb.Rights,
            "D=" + DockerCommands.Quote(stacksDir) + "; echo \"user=$(id -un)\"; echo \"groups=$(id -nG)\"; "
            + "if docker info --format '{{.ServerVersion}}' >/dev/null 2>&1; then echo socket=ok; else echo socket=no; fi; "
            + "if docker compose version >/dev/null 2>&1; then echo compose=ok; else echo compose=no; fi; "
            + "if docker buildx version >/dev/null 2>&1; then echo buildx=ok; else echo buildx=no; fi; "
            + "if [ -d \"$D\" ]; then if [ -w \"$D\" ]; then echo dir=rw; else echo dir=ro; fi; else echo dir=none; fi; "
            + "if grep -qsE '\"(auths|credsStore|credHelpers)\"' \"$HOME/.docker/config.json\"; then echo registry=yes; else echo registry=no; fi; true",
            ReadOnly: DockerReadRules.Rights);
}
