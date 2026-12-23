namespace Wilco.FakePve;

/// <summary>PBS identities: creation account, wilco accounts and tokens, ACLs read and removed, in the real PBS format.</summary>
public sealed partial class FakePbsState
{
    /// <summary>Account creation token set by root ("See the preparation"), secret = that of the options.</summary>
    public const string ProvisioningTokenId = "wilco-provision@pbs!provision";

    private readonly Dictionary<string, string> _UserComments = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _TokenExpires = new(StringComparer.Ordinal);
    private readonly Dictionary<string, bool> _AclPropagate = new(StringComparer.Ordinal);
    private readonly HashSet<string> _DisabledUsers = new(StringComparer.Ordinal);

    /// <summary>Created accounts (tests): identifier → comment.</summary>
    public IReadOnlyDictionary<string, string?> CreatedUsers
    {
        get
        {
            lock (_Lock)
                return _CreatedUsers.Keys.ToDictionary(u => u, u => _UserComments.GetValueOrDefault(u), StringComparer.Ordinal);
        }
    }

    /// <summary>Set ACLs (tests): "path|role|auth-id|0 or 1".</summary>
    public IReadOnlyList<string> AclEntries
    {
        get
        {
            lock (_Lock)
                return [.. _Acls.Order(StringComparer.Ordinal).Select(k => $"{k}|{(_AclPropagate.GetValueOrDefault(k, true) ? 1 : 0)}")];
        }
    }

    /// <summary>An account in the format of GET /access/users (tokens with their full identifier when <c>include_tokens=1</c>).</summary>
    private Dictionary<string, object?> UserRow(string userid, bool includeTokens)
    {
        var row = new Dictionary<string, object?> { ["userid"] = userid, ["enable"] = !_DisabledUsers.Contains(userid) };
        if (_UserComments.TryGetValue(userid, out var comment))
            row["comment"] = comment;
        if (includeTokens && _CreatedUsers.TryGetValue(userid, out var tokens))
            row["tokens"] = tokens.Select(t => new Dictionary<string, object?>
            {
                ["tokenid"] = $"{userid}!{t}", ["enable"] = true, ["expire"] = _TokenExpires.GetValueOrDefault($"{userid}!{t}")
            }).ToList();
        return row;
    }

    /// <summary>DELETE /access/users/{userid} (Permissions.Modify): the account, its tokens and their ACLs go, as on PBS.</summary>
    internal void DeleteUser(string authId, string userid)
    {
        lock (_Lock)
        {
            Require(authId, "/access/users", "Permissions.Modify");
            if (!_CreatedUsers.Remove(userid, out var tokens))
                throw new FakePveException(400, $"user '{userid}' does not exist.");
            foreach (var token in tokens)
                ForgetAuthId($"{userid}!{token}");
            ForgetAuthId(userid);
            _UserComments.Remove(userid);
            _DisabledUsers.Remove(userid);
        }
    }

    /// <summary>PUT /access/users/{userid}: reactivation (enable=1) or deactivation (enable=0).</summary>
    internal void UpdateUser(string authId, string userid, IFormCollection form)
    {
        lock (_Lock)
        {
            Require(authId, "/access/users", "Permissions.Modify");
            if (!_CreatedUsers.ContainsKey(userid))
                throw new FakePveException(400, $"user '{userid}' does not exist.");
            if (form["enable"].ToString() is "0" or "false")
                _DisabledUsers.Add(userid);
            else if (form["enable"].ToString() is "1" or "true")
                _DisabledUsers.Remove(userid);
        }
    }

    /// <summary>GET /access/acl (Sys.Audit on /access/acl): path, ugid, ugid_type, roleid, propagate (real booleans).</summary>
    internal List<Dictionary<string, object?>> AclList(string authId)
    {
        lock (_Lock)
        {
            Require(authId, "/access/acl", "Sys.Audit");
            return
            [
                .. _Acls.Order(StringComparer.Ordinal).Select(k => k.Split('|')).Select(p => new Dictionary<string, object?>
                {
                    ["path"] = p[0], ["roleid"] = p[1], ["ugid"] = p[2], ["ugid_type"] = "user", ["propagate"] = _AclPropagate.GetValueOrDefault(string.Join('|', p), true)
                })
            ];
        }
    }

    private void ForgetAuthId(string authId)
    {
        foreach (var key in _Acls.Where(k => k.EndsWith("|" + authId, StringComparison.Ordinal)).ToList())
        {
            _Acls.Remove(key);
            _AclPropagate.Remove(key);
        }
    }
}
