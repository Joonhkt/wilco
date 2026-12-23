namespace Entities.Services;

/// <summary>Step of an assistant: a single model for maintenance, tools and the removal of a node.</summary>
public enum WizardStep
{
    /// <summary>Prepare: the target (datacenter, node) and the choices.</summary>
    Prepare,

    /// <summary>Verify: the computed preview, what blocks.</summary>
    Verify,

    /// <summary>Launch: everything is ready, the button is enabled.</summary>
    Launch
}

/// <summary>Current step of an assistant (pure core, tested): "1 Prepare · 2 Verify · 3 Launch".</summary>
public static class WizardSteps
{
    public static IReadOnlyList<WizardStep> All { get; } = [WizardStep.Prepare, WizardStep.Verify, WizardStep.Launch];

    /// <summary>Prepare while the target is missing; Verify while the preview is missing or blocks; Launch otherwise.</summary>
    /// <param name="targetChosen">Datacenter and node (or tool choice) made.</param>
    /// <param name="previewed">Preview computed.</param>
    /// <param name="blocked">The preview refuses the launch.</param>
    public static WizardStep Current(bool targetChosen, bool previewed, bool blocked) =>
        !targetChosen ? WizardStep.Prepare : previewed && !blocked ? WizardStep.Launch : WizardStep.Verify;
}
