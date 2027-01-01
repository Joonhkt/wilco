using System.Globalization;
using System.Security.Cryptography;

namespace Wilco.FakePve;

/// <summary>
///     Session of a root account ("wilco creates the token", "New datacenter" wizard) in the Proxmox VE 9 format:
///     <c>POST /access/ticket</c> (password <see cref="FakePveOptions.RootPassword" />, TOTP second factor if
///     <see cref="FakePveOptions.RootTotp" />: first call <c>NeedTFA=1</c> with a partial ticket, second call
///     <c>password=totp:&lt;code&gt;</c> and <c>tfa-challenge</c>), then, with <c>Authorization: PVEAuthCookie=&lt;ticket&gt;</c> and the
///     <c>CSRFPreventionToken</c> on a write: version, users (<c>full=1</c>), roles, creation of user, of role (or
///     <c>append=1</c>), ACL and token (secret returned once). The user of the configured token exists by default with that token (case "already
///     present"), admin@pve too, without the wilco mark (case "someone else's user"). Created tokens are then accepted like
///     the configured token.
/// </summary>
public sealed partial class FakePveState
{
    private readonly object _RootLock = new();
    private readonly Dictionary<string, string> _RootTickets = new(StringComparer.Ordinal);
    private readonly HashSet<string> _RootPartialTickets = new(StringComparer.Ordinal);
    private Dictionary<string, Dictionary<string, string>>? _RootUsers;
    private readonly Dictionary<string, string> _RootUserComments = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _RootRoles = new(StringComparer.Ordinal) { ["PVEAuditor"] = "Datastore.Audit,Pool.Audit,Sys.Audit,VM.Audit" };
    private readonly List<(string Path, string User, string Role)> _RootAcl = [];

    /// <summary>Test: the ACLs set by the root session (path, user, role).</summary>
    public IReadOnlyList<(string Path, string User, string Role)> RootAcl()
    {
        lock (_RootLock)
            return [.. _RootAcl];
    }

    /// <summary>Test: the privileges of a role (null if it does not exist).</summary>
    public string? RootRole(string role)
    {
        lock (_RootLock)
            return _RootRoles.GetValueOrDefault(role);
    }

    /// <summary>Test: a role already there (set by someone else or by the commands).</summary>
    public void SeedRootRole(string role, string privileges)
    {
        lock (_RootLock)
            _RootRoles[role] = privileges;
    }

    /// <summary>Token created by the root session ("PVEAPIToken=user!nom=secret"): accepted like the configured token.</summary>
    internal bool AuthenticateRootToken(string header)
    {
        const string prefix = "PVEAPIToken=";
        if (!header.StartsWith(prefix, StringComparison.Ordinal))
            return false;
        var rest = header[prefix.Length..];
        var bang = rest.IndexOf('!', StringComparison.Ordinal);
        var equal = rest.IndexOf('=', StringComparison.Ordinal);
        if (bang < 0 || equal < bang)
            return false;
        lock (_RootLock)
            return RootUsers().TryGetValue(rest[..bang], out var tokens) && tokens.TryGetValue(rest[(bang + 1)..equal], out var secret)
                   && secret.Length > 0 && string.Equals(secret, rest[(equal + 1)..], StringComparison.Ordinal);
    }

    /// <summary>Request of the root session: handled here (true), otherwise left to the rest of the fake (false).</summary>
    internal async Task<bool> RootAccessAsync(HttpContext context)
    {
        var path = context.Request.Path.Value ?? "";
        const string api = "/api2/json/";
        if (!path.StartsWith(api, StringComparison.Ordinal))
            return false;
        var route = path[api.Length..];
        var method = context.Request.Method;
        if (method == "POST" && route == "access/ticket")
        {
            await LoginAsync(context);
            return true;
        }

        var header = context.Request.Headers.Authorization.ToString();
        const string cookie = "PVEAuthCookie=";
        if (!header.StartsWith(cookie, StringComparison.Ordinal))
            return false;
        string? csrf;
        lock (_RootLock)
            csrf = _RootTickets.GetValueOrDefault(Uri.UnescapeDataString(header[cookie.Length..]));
        if (csrf is null)
        {
            await RootErrorAsync(context, 401, "authentication failure");
            return true;
        }

        if (method != "GET" && !string.Equals(context.Request.Headers["CSRFPreventionToken"].ToString(), csrf, StringComparison.Ordinal))
        {
            await RootErrorAsync(context, 401, "Permission denied - invalid csrf token");
            return true;
        }

        var form = method == "GET" ? [] : await FakePveApp.FormAsync(context.Request);
        var segments = route.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.UnescapeDataString).ToArray();
        try
        {
            object? data;
            lock (_RootLock)
                data = (method, segments) switch
                {
                    ("GET", ["version"]) => Version(),
                    ("GET", ["access", "users"]) => RootUsers().Select(u => new Dictionary<string, object?>
                    {
                        ["userid"] = u.Key, ["enable"] = 1, ["expire"] = 0, ["comment"] = _RootUserComments.GetValueOrDefault(u.Key),
                        ["tokens"] = u.Value.Keys.Count == 0 ? null : u.Value.Keys.Select(t => new Dictionary<string, object?> { ["tokenid"] = t, ["privsep"] = 0, ["expire"] = 0 }).ToList()
                    }).ToList(),
                    ("GET", ["access", "acl"]) => _RootAcl.Select(a => new Dictionary<string, object?>
                    {
                        ["path"] = a.Path, ["type"] = "user", ["ugid"] = a.User, ["roleid"] = a.Role, ["propagate"] = 1
                    }).ToList(),
                    ("GET", ["access", "roles"]) => _RootRoles.Select(r => new Dictionary<string, object?> { ["roleid"] = r.Key, ["privs"] = r.Value, ["special"] = r.Key == "PVEAuditor" ? 1 : 0 }).ToList(),
                    ("POST", ["access", "users"]) => CreateRootUser(form),
                    ("POST", ["access", "roles"]) => CreateRootRole(form),
                    ("PUT", ["access", "roles", var role]) => AppendRootRole(role, form),
                    ("PUT", ["access", "acl"]) => SetRootAcl(form),
                    ("POST", ["access", "users", var user, "token", var name]) => CreateRootToken(user, name, form),
                    _ => throw new FakePveException(501, $"Method '{method} /{route}' not implemented")
                };
            await context.Response.WriteAsJsonAsync(new Dictionary<string, object?> { ["data"] = data });
        }
        catch (FakePveException ex)
        {
            await RootErrorAsync(context, ex.Status, ex.Message);
        }

        return true;
    }

    private Dictionary<string, Dictionary<string, string>> RootUsers()
    {
        if (_RootUsers is not null)
            return _RootUsers;
        _RootUsers = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal)
        {
            ["root@pam"] = new(StringComparer.Ordinal),
            // A user that is not wilco's (without its mark): the "someone else's user" case of the demo (token admin@pve!…).
            ["admin@pve"] = new(StringComparer.Ordinal)
        };
        _RootUserComments["admin@pve"] = "Admin";
        // The user of the configured token exists, created by wilco (its mark), with that token: the "token already present" case of the demo.
        var bang = Options.TokenId.IndexOf('!', StringComparison.Ordinal);
        if (bang > 0)
        {
            _RootUsers[Options.TokenId[..bang]] = new Dictionary<string, string>(StringComparer.Ordinal) { [Options.TokenId[(bang + 1)..]] = "" };
            _RootUserComments[Options.TokenId[..bang]] = "wilco jeton-auto";
        }
        return _RootUsers;
    }

    private async Task LoginAsync(HttpContext context)
    {
        var form = await FakePveApp.FormAsync(context.Request);
        var user = form.GetValueOrDefault("username") ?? "";
        var password = form.GetValueOrDefault("password") ?? "";
        var totp = Options.RootTotp;
        Dictionary<string, object?>? data = null;
        lock (_RootLock)
        {
            if (form.GetValueOrDefault("tfa-challenge") is { } challenge)
            {
                // Second call: the partial ticket and "totp:<code>".
                if (_RootPartialTickets.Remove(challenge) && totp is not null && password == "totp:" + totp)
                    data = Ticket(user, partial: false);
            }
            else if (user == "root@pam" && password == Options.RootPassword)
                data = Ticket(user, partial: totp is not null);
        }

        if (data is null)
            await RootErrorAsync(context, 401, "authentication failure");
        else
            await context.Response.WriteAsJsonAsync(new Dictionary<string, object?> { ["data"] = data });
    }

    private Dictionary<string, object?> Ticket(string user, bool partial)
    {
        var stamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString("X8", CultureInfo.InvariantCulture);
        var ticket = $"PVE:{user}:{stamp}::{(partial ? "!tfa!" : "")}{Convert.ToBase64String(RandomNumberGenerator.GetBytes(24))}";
        var csrf = $"{stamp}:{Convert.ToBase64String(RandomNumberGenerator.GetBytes(16))}";
        if (partial)
            _RootPartialTickets.Add(ticket);
        else
            _RootTickets[ticket] = csrf;
        var data = new Dictionary<string, object?> { ["username"] = user, ["ticket"] = ticket, ["CSRFPreventionToken"] = csrf, ["cap"] = new Dictionary<string, object?>() };
        if (partial)
            data["NeedTFA"] = 1;
        return data;
    }

    private object? CreateRootUser(Dictionary<string, string> form)
    {
        var user = form.GetValueOrDefault("userid") ?? throw new FakePveException(400, "userid: property is missing and it is not optional");
        if (RootUsers().ContainsKey(user))
            throw new FakePveException(500, $"create user failed: user '{user}' already exists");
        RootUsers()[user] = new Dictionary<string, string>(StringComparer.Ordinal);
        if (form.GetValueOrDefault("comment") is { } comment)
            _RootUserComments[user] = comment;
        return null;
    }

    private object? CreateRootRole(Dictionary<string, string> form)
    {
        var role = form.GetValueOrDefault("roleid") ?? throw new FakePveException(400, "roleid: property is missing and it is not optional");
        if (_RootRoles.ContainsKey(role))
            throw new FakePveException(500, $"role '{role}' already exists");
        _RootRoles[role] = form.GetValueOrDefault("privs") ?? "";
        return null;
    }

    private object? AppendRootRole(string role, Dictionary<string, string> form)
    {
        if (!_RootRoles.TryGetValue(role, out var privs))
            throw new FakePveException(500, $"role '{role}' does not exist");
        if (form.GetValueOrDefault("append") != "1")
            throw new FakePveException(400, "le faux ne remplace jamais les privilèges d'un rôle");
        _RootRoles[role] = string.Join(',', privs.Split(',', StringSplitOptions.RemoveEmptyEntries).Union((form.GetValueOrDefault("privs") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries)));
        return null;
    }

    private object? SetRootAcl(Dictionary<string, string> form)
    {
        var user = form.GetValueOrDefault("users") ?? "";
        var role = form.GetValueOrDefault("roles") ?? "";
        if (!RootUsers().ContainsKey(user))
            throw new FakePveException(500, $"user '{user}' does not exist");
        if (!_RootRoles.ContainsKey(role))
            throw new FakePveException(400, $"role '{role}' does not exist");
        _RootAcl.Add((form.GetValueOrDefault("path") ?? "/", user, role));
        return null;
    }

    private Dictionary<string, object?> CreateRootToken(string user, string name, Dictionary<string, string> form)
    {
        if (!RootUsers().TryGetValue(user, out var tokens))
            throw new FakePveException(500, $"no such user ('{user}')");
        if (tokens.ContainsKey(name))
            throw new FakePveException(400, $"Token already exists.");
        var secret = Guid.NewGuid().ToString();
        tokens[name] = secret;
        return new Dictionary<string, object?>
        {
            ["full-tokenid"] = $"{user}!{name}", ["value"] = secret,
            ["info"] = new Dictionary<string, object?> { ["privsep"] = int.Parse(form.GetValueOrDefault("privsep") ?? "1", CultureInfo.InvariantCulture), ["expire"] = 0 }
        };
    }

    private static async Task RootErrorAsync(HttpContext context, int status, string message)
    {
        context.Response.StatusCode = status;
        if (context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpResponseFeature>() is { } feature)
            feature.ReasonPhrase = message;
        await context.Response.WriteAsJsonAsync(new Dictionary<string, object?> { ["data"] = null, ["message"] = message + "\n" });
    }
}
