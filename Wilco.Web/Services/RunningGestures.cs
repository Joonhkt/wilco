namespace Wilco.Services;

/// <summary>
///     Actions being sent in a circuit (a single execution flow at a time), by label (which names the targeted object): a double-click leaves
///     before the button is greyed on screen, the same action still in progress is not run again (otherwise two migrations of the same VM, the
///     second "Task stopped").
/// </summary>
internal sealed class RunningGestures
{
    private readonly HashSet<string> _Labels = new(StringComparer.Ordinal);

    /// <summary>Takes the action: null if it is already in progress, otherwise what gives it back (to release at the end of the submission).</summary>
    public IDisposable? TryEnter(string label) => _Labels.Add(label) ? new Entry(_Labels, label) : null;

    private sealed class Entry(HashSet<string> labels, string label) : IDisposable
    {
        public void Dispose() => labels.Remove(label);
    }
}
