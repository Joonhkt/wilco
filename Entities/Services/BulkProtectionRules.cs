namespace Entities.Services;

/// <summary>Inventory bulk bar: "Protect" and "Remove protection" grayed out when everything is already done.</summary>
public static class BulkProtectionRules
{
    /// <summary>
    ///     Nothing left to do for this action: all the ticked VMs have been read and are already in the desired state. <paramref name="states" />:
    ///     protected (true), not protected (false) or not read yet (null) for each ticked VM (templates left out); an unread VM keeps the button
    ///     active.
    /// </summary>
    public static bool NothingToDo(IReadOnlyCollection<bool?> states, bool protect)
    {
        ArgumentNullException.ThrowIfNull(states);
        return states.Count > 0 && states.All(s => s is { } on && on == protect);
    }
}
