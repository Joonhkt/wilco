namespace Entities.Services;

/// <summary>Pure rules of the "See all" side panel and of the reading of actual space (VM page).</summary>
public static class PanelRules
{
    /// <summary>Focus moves to the panel only when it opens: a refresh of the page does not take it back.</summary>
    public static bool ShouldFocus(bool wasOpen, bool open) => open && !wasOpen;

    /// <summary>The panel stays open as long as there are rows to show; without them it closes and will not reopen on its own.</summary>
    public static bool KeepOpen(bool open, int rows) => open && rows > 0;

    /// <summary>Actual space is read again when the VM or the reading state changes, and at each refresh of the page (new reading of the VM).</summary>
    public static bool NeedsRead(string? readFor, string key, object? readToken, object? token) =>
        key != readFor || !ReferenceEquals(readToken, token);
}
