using Entities.Services;

namespace Wilco.Services;

/// <summary>
///     Drafts of the "New schedule" page (action scheduler): if you leave the page and come back to it in the same
///     session, the input is kept (circuit memory, nothing is saved). One key per schedule: 0 for a new one.
/// </summary>
internal sealed class ActionPlannerDraft
{
    private readonly Dictionary<int, ActionPlannerForm> _Forms = [];

    public ActionPlannerForm? Get(int id) => _Forms.GetValueOrDefault(id);

    public void Set(int id, ActionPlannerForm form) => _Forms[id] = form;

    public void Clear(int id) => _Forms.Remove(id);
}
