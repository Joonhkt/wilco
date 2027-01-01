using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace Entities.Services;

/// <summary>
///     Preview then application of a bulk action by an MCP tool: the preview returns an identifier derived from what it shows (tool,
///     datacenter, objects, choices, option); the application asks for it again, recomputes the preview and refuses if it changed. Without a table.
///     Single use: in an MCP call (<see cref="BeginCall" />), an accepted preview is consumed; the same previewId replayed
///     is refused (<see cref="McpPreviewReplayException" />) until the next preview shown (call without previewId or outdated).
/// </summary>
public static class McpPreviewRules
{
    /// <summary>Length of the identifier (hexadecimal characters of the hash).</summary>
    public const int Length = 12;

    /// <summary>Specific to the process: an identifier is only known from a preview shown; after a restart, the preview is asked for again.</summary>
    private static readonly byte[] _Secret = RandomNumberGenerator.GetBytes(32);

    /// <summary>
    ///     Identifier of the preview: the same for the same objects in any order, another one as soon as an element changes, or for another API key
    ///     (<see cref="BeginCall" />).
    /// </summary>
    public static string Id(string tool, string datacenter, IEnumerable<string> items, string? choice, bool option)
    {
        // Each part prefixed with its length: no split of two different lists gives the same text.
        var text = new StringBuilder();
        foreach (var part in (IEnumerable<string>)[_Call.Value?.Key ?? "", tool, datacenter, choice ?? "", option ? "1" : "0", .. items.Order(StringComparer.Ordinal)])
            text.Append(part.Length).Append(':').Append(part).Append(';');
        return Convert.ToHexStringLower(HMACSHA256.HashData(_Secret, Encoding.UTF8.GetBytes(text.ToString())))[..Length];
    }

    /// <summary>Digest of a text cut in a name that is kept (arming request): the same for every key and after a restart, never a preview identifier.</summary>
    public static string Digest(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..Length];

    /// <summary>Previews already applied by an MCP call, made usable again by the next preview shown.</summary>
    private static readonly ConcurrentDictionary<string, byte> _Used = new(StringComparer.OrdinalIgnoreCase);

    private static readonly AsyncLocal<McpPreviewCall?> _Call = new();

    /// <summary>
    ///     Opens the current MCP call (tool filter): its accepted previews are consumed, a replayed previewId is noted in it. <paramref name="key" />:
    ///     API key of the call, its previews are its own.
    /// </summary>
    public static McpPreviewCall BeginCall(string? key = null)
    {
        var call = new McpPreviewCall(_Used, key);
        _Call.Value = call;
        return call;
    }

    /// <summary>Action of the current MCP call that is not done yet (arming to be requested): its accepted previews remain usable.</summary>
    public static void ReleaseCurrent()
    {
        if (_Call.Value is not { } call)
            return;
        call.Started = false;
        call.Release();
    }

    /// <summary>The action of the current MCP call starts: part of it may be done from now on, its previews are no longer given back on an error.</summary>
    public static void StartCurrent()
    {
        if (_Call.Value is { } call)
            call.Started = true;
    }

    /// <summary>
    ///     The given identifier is that of the recomputed preview (spaces and case ignored); otherwise the tool refuses and returns the new preview, which
    ///     becomes usable once again. In an MCP call, the accepted preview is consumed atomically: replayed, it throws
    ///     <see cref="McpPreviewReplayException" />.
    /// </summary>
    public static bool Check(string expected, string? given)
    {
        var call = _Call.Value;
        if (given is null || !string.Equals(expected, given.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            // Preview shown again: it allows one more application.
            if (call is not null)
                _Used.TryRemove(expected, out _);
            return false;
        }

        if (call is null)
            return true;
        if (!_Used.TryAdd(expected, 0))
        {
            call.Replayed = expected;
            throw new McpPreviewReplayException();
        }

        call.Consumed.Add(expected);
        return true;
    }
}

/// <summary>Current MCP call: previews it consumed, replayed previewId it presented.</summary>
public sealed class McpPreviewCall
{
    private readonly ConcurrentDictionary<string, byte> _Used;

    internal McpPreviewCall(ConcurrentDictionary<string, byte> used, string? key) => (_Used, Key) = (used, key);

    /// <summary>API key of the call.</summary>
    internal string? Key { get; }

    internal List<string> Consumed { get; } = [];

    /// <summary>previewId already applied, presented a second time by this call; null otherwise.</summary>
    public string? Replayed { get; internal set; }

    /// <summary>The action has started (<see cref="McpPreviewRules.StartCurrent" />).</summary>
    internal bool Started { get; set; }

    /// <summary>Action refused (nothing is done: wrong retyped name, permission, arming): its previews remain usable. None once it has started.</summary>
    public void Release()
    {
        if (Started)
            return;
        foreach (var id in Consumed)
            _Used.TryRemove(id, out _);
        Consumed.Clear();
    }
}

/// <summary>previewId already applied, replayed: nothing is done, a new preview is needed.</summary>
public sealed class McpPreviewReplayException() : InvalidOperationException("previewId already used");
