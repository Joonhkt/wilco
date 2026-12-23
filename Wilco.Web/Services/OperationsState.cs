using Entities.Models;

namespace Wilco.Services;

/// <summary>
///     The person's operations tracked live by the task banner (one per circuit), read by the Operations menu of the header;
///     menu open: the banner hides (not two lists on screen).
/// </summary>
internal sealed class OperationsState
{
    public IReadOnlyList<TaskDto> Tasks { get; private set; } = [];
    public IReadOnlyList<JobDto> Jobs { get; private set; } = [];

    /// <summary>Running rows (jobs and standalone tasks), badge of the button.</summary>
    public int Running { get; private set; }

    public bool PanelOpen { get; private set; }

    public event Action? Changed;

    /// <summary>Banner rows; nothing is signaled if they have not changed (no extra render of the menu and the banner).</summary>
    public void Publish(IReadOnlyList<TaskDto> tasks, IReadOnlyList<JobDto> jobs, int running)
    {
        if (running == Running && tasks.SequenceEqual(Tasks) && jobs.SequenceEqual(Jobs))
            return;
        Tasks = tasks;
        Jobs = jobs;
        Running = running;
        Changed?.Invoke();
    }

    public void SetPanelOpen(bool open)
    {
        if (PanelOpen == open)
            return;
        PanelOpen = open;
        Changed?.Invoke();
    }
}
