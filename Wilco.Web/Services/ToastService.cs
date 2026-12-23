using Entities.Models;
using Entities.Services;

namespace Wilco.Services;

internal enum ToastType
{
    Success,
    Error,
    Warning,
    Info
}

/// <remarks>
///     <c>Error</c> carries the original API error: the technical details (Proxmox response) do not fit
///     in a toast and are viewed through the "Details" action.
/// </remarks>
/// <remarks>
///     No more toast for an operation: neither "started", nor "done", nor task failure; everything goes through My tasks, which shows
///     the row that arrives and the one that finishes. A toast remains for what is not a task (input error, immediate refusal by the API before
///     any task, copy to clipboard); a ratchet test checks it.
/// </remarks>
/// <remarks>
///     <c>Retry</c>: "Retry" of a failure; the callback goes through the same path as the first attempt (confirmation window,
///     target and arming for a write), never a direct replay of a write.
/// </remarks>
internal sealed record ToastMessage(Guid Id, ToastType Type, string Message, string? Title, ErrorDetail? Error = null, ToastLink? Link = null,
    Func<Task>? Retry = null, Func<Task>? Undo = null, TimeSpan? Lifetime = null);

/// <summary>Link of a toast ("View the operation"): relative address of the application and label.</summary>
/// <remarks><c>Action</c>: the link runs an action ("Force stop"): without an arrow, reserved for pages.</remarks>
internal sealed record ToastLink(string Href, string Label, bool Action = false, bool NewTab = false);

/// <summary>Native toast notification service (apart from operations: see <see cref="ToastMessage" />).</summary>
internal interface IToastService
{
    event Action<ToastMessage>? OnShow;
    void ShowSuccess(string message, string? title = null);
    void ShowError(string message, string? title = null);

    /// <summary>Error of an API response, with access to the technical details. To be preferred for any error coming from the API.</summary>
    void ShowError(ErrorDetail? error, string fallbackMessage, string? title = null);

    /// <summary>
    ///     Like <see cref="ShowError(ErrorDetail?, string, string?)" />, with "Retry": <paramref name="retry" /> replays the action through
    ///     the same path as the first attempt (a write reopens its window, target and arming asked again).
    /// </summary>
    void ShowError(ErrorDetail? error, string fallbackMessage, string? title, Func<Task> retry);

    /// <summary>
    ///     Undo rather than confirm: the action is already done on screen, "Cancel" undoes it for <paramref name="lifetime" />; reserved for actions
    ///     without arming, reversible and outside Proxmox.
    /// </summary>
    void ShowUndo(string message, Func<Task> undo, TimeSpan lifetime);

    void ShowWarning(string message, string? title = null);
    void ShowInfo(string message, string? title = null);

    /// <summary>Toast with a link to the page concerned.</summary>
    void Show(ToastType type, string message, ToastLink link, string? title = null);
}

internal sealed class ToastService : IToastService
{
    public event Action<ToastMessage>? OnShow;

    public void ShowSuccess(string message, string? title = null) => Show(ToastType.Success, message, title);

    public void ShowError(string message, string? title = null) => Show(ToastType.Error, message, title);

    /// <summary>API error; an action put on hold for another admin is not one: the request has been sent.</summary>
    public void ShowError(ErrorDetail? error, string fallbackMessage, string? title = null) => ShowError(error, fallbackMessage, title, retry: null);

    public void ShowError(ErrorDetail? error, string fallbackMessage, string? title, Func<Task>? retry)
    {
        if (error is { Code: ApiErrorCodes.AdminConfirmationPending, Message: { Length: > 0 } sent })
            Show(ToastType.Success, sent, title);
        else
            Show(ToastType.Error, string.IsNullOrWhiteSpace(error?.Message) ? fallbackMessage : error.Message, title, error, retry);
    }

    public void ShowUndo(string message, Func<Task> undo, TimeSpan lifetime) =>
        OnShow?.Invoke(new ToastMessage(Guid.NewGuid(), ToastType.Info, FrenchText.Elide(message), null, Undo: undo, Lifetime: lifetime));

    public void ShowWarning(string message, string? title = null) => Show(ToastType.Warning, message, title);

    public void ShowInfo(string message, string? title = null) => Show(ToastType.Info, message, title);

    public void Show(ToastType type, string message, ToastLink link, string? title = null) =>
        OnShow?.Invoke(new ToastMessage(Guid.NewGuid(), type, FrenchText.Elide(message), title, Link: link));

    private void Show(ToastType type, string message, string? title, ErrorDetail? error = null, Func<Task>? retry = null) =>
        OnShow?.Invoke(new ToastMessage(Guid.NewGuid(), type, FrenchText.Elide(message), title, error, Retry: retry));
}
