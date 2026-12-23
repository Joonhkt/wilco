namespace Entities.Models;

/// <summary>
///     "Explain" an alert: alert text, check name and object type. The names known to the page (object,
///     datacenter, items) are removed from the text by the API before any sending, along with IP addresses and host names.
/// </summary>
public sealed record AiExplainRequest
{
    public required string Text { get; init; }

    /// <summary>Check that produced the alert ("node-ram"…), or tool of a task.</summary>
    public string? Check { get; init; }

    /// <summary>Object type (Health family: Node, Storage, Ceph…).</summary>
    public string? Kind { get; init; }

    /// <summary>
    ///     Application context: the screen where the alert is displayed and, for a task, its exact type. Without proper names: repeated to the
    ///     model so that it answers about this case and not in general. Null: nothing more.
    /// </summary>
    public string? Context { get; init; }

    /// <summary>Names to mask (object, datacenter, VM, clients): never sent.</summary>
    public IReadOnlyList<string> Names { get; init; } = [];

    /// <summary>
    ///     Aliases in the text ("node-1") and the real name of each one: the text only carries the aliases, the API puts the names back in the
    ///     response (the real name is never sent to the AI; <see cref="Names" /> masks it too). Empty: nothing to restore.
    /// </summary>
    public IReadOnlyDictionary<string, string> Aliases { get; init; } = new Dictionary<string, string>();

    /// <summary>
    ///     Actions known to wilco that are possible on the object: the model can suggest one, which the person then applies
    ///     (confirmation, arming, audit). Empty: explanation only.
    /// </summary>
    public IReadOnlyList<AiSolutionAction> Actions { get; init; } = [];

    /// <summary>History title ("Shut down ci-runner-01"): kept for its author, never sent to the AI.</summary>
    public string? Subject { get; init; }

    /// <summary>
    ///     Full log of the item (Proxmox task, shell output, object state), masked by the API: never sent to {app}'s AI,
    ///     only included in the text to copy after the last "It doesn't work".
    /// </summary>
    public string? FullLog { get; init; }

    /// <summary>Targeted VM or container (suggested action and links): kept with the conversation to reopen it as a page, never sent to the AI.</summary>
    public AiTargetRef? Target { get; init; }
}

/// <summary>VM or container of an explanation: datacenter, number, name, node; never sent to the AI (only the number, as "{vmid}").</summary>
public sealed record AiTargetRef(string DatacenterId, string DatacenterName, int VmId, string Name, string? Node);

/// <summary>Form of a suggested solution: a {app} action, a command to copy, a {app} screen.</summary>
public enum AiSolutionKind
{
    Action,
    Command,
    Link
}

/// <summary>{app} screen that a solution can open (word in the response: sante, taches, fiche-vm, datacenter).</summary>
public enum AiScreen
{
    Health,
    Tasks,
    Guest,
    Datacenter
}

/// <summary>
///     Concrete solution: an action (opened in its usual window: arming, rights checked again, audit), a command to copy
///     (never run) or a screen to open; short <see cref="Title" /> written by the AI.
/// </summary>
public sealed record AiSolutionDto
{
    public AiSolutionKind Kind { get; init; }
    public required string Title { get; init; }
    public AiSolutionAction? Action { get; init; }
    public string? Command { get; init; }
    public AiScreen? Screen { get; init; }
}

/// <summary>Action started from a solution, and its outcome ("started", "cancelled", failure message): included by "It doesn't work".</summary>
public sealed record AiGestureReport
{
    public AiSolutionAction Action { get; init; }
    public string? Outcome { get; init; }
}

/// <summary>A conversation of the history ("Conversations" tab of Tasks), visible to its author only.</summary>
public sealed record AiConversationSummaryDto
{
    public long Id { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public required string Subject { get; init; }
    public string? Kind { get; init; }
    public string? TargetName { get; init; }
    public string? DatacenterName { get; init; }

    /// <summary>Number of "It doesn't work" used.</summary>
    public int Retries { get; init; }

    /// <summary>Action started from a solution (the last one), null: none.</summary>
    public AiSolutionAction? Gesture { get; init; }
}

/// <summary>Conversation reopened as a page: its summary, what was sent (masked), each turn and the target.</summary>
public sealed record AiConversationDto
{
    public required AiConversationSummaryDto Summary { get; init; }

    /// <summary>Text sent to the AI, already masked.</summary>
    public string Sent { get; init; } = "";

    public string? GestureOutcome { get; init; }
    public AiTargetRef? Target { get; init; }

    /// <summary>Actions offered to the AI (already filtered by the person's rights): those that a pasted response can suggest.</summary>
    public IReadOnlyList<AiSolutionAction> Actions { get; init; } = [];

    /// <summary>Last turn: explanation, solutions, remaining attempts, text to copy.</summary>
    public required AiExplanationDto Latest { get; init; }

    /// <summary>Solutions of the previous turns (already tried).</summary>
    public IReadOnlyList<AiSolutionDto> Tried { get; init; } = [];
}

/// <summary>Solution that "Explain" can suggest applying: an action known to wilco on the task's VM or container.</summary>
public enum AiSolutionAction
{
    Start,
    Shutdown,
    Stop,
    Reboot,
    Unlock
}

/// <summary>Plain explanation, in three sentences at most.</summary>
public sealed record AiExplanationDto
{
    public required string Text { get; init; }

    /// <summary>Response refused by the model: <see cref="Text" /> only says "Explanation unavailable".</summary>
    public bool Refused { get; init; }

    /// <summary>Response kept from a previous call (same alert).</summary>
    public bool Cached { get; init; }

    /// <summary>One or two concrete solutions (action, command, screen), in the AI's order.</summary>
    public IReadOnlyList<AiSolutionDto> Solutions { get; init; } = [];

    /// <summary>Conversation kept in the history ("It doesn't work", "Open as a page"); null: response refused.</summary>
    public long? ConversationId { get; init; }

    /// <summary>Number of "It doesn't work" already used, and the cap ("ia.essais" setting).</summary>
    public int Retries { get; init; }

    public int MaxRetries { get; init; }

    /// <summary>After the last attempt: text ready to copy for another AI or for support (without a new call); null before.</summary>
    public string? Handoff { get; init; }

    /// <summary>
    ///     Last read command run from a solution of this turn ("Run") and its output: shown below the solution,
    ///     included (masked) by the next "It doesn't work"; null: none.
    /// </summary>
    public AiCommandRunDto? Run { get; init; }
}

/// <summary>
///     Where a command suggested by the AI runs: on the Proxmox node (qm, pct, ceph…), in the targeted VM or container, or
///     unknown (no target): then only "Copy".
/// </summary>
public enum AiCommandWhere
{
    Unknown,
    Host,
    Guest
}

/// <summary>"Run" a read command suggested in a conversation: the exact command shown at confirmation.</summary>
public sealed record AiCommandRequest
{
    public long ConversationId { get; init; }
    public required string Command { get; init; }
}

/// <summary>Read command that was run ("Run"): where, on what, its output (secrets masked, 64 KB at most) and its exit code.</summary>
public sealed record AiCommandRunDto
{
    public required string Command { get; init; }
    public AiCommandWhere Where { get; init; }

    /// <summary>Node, VM or container where it ran ("pve1", "VM 104 web-01").</summary>
    public string Target { get; init; } = "";

    public string Output { get; init; } = "";

    /// <summary>Output cut to <c>AiCommandRules.MaxOutput</c> characters.</summary>
    public bool Truncated { get; init; }

    /// <summary>Exit code of the command (null: unknown).</summary>
    public int? ExitCode { get; init; }

    public DateTimeOffset At { get; init; }
}

/// <summary>Where the API finds the Claude API key.</summary>
public enum AiKeySource
{
    None,

    /// <summary>Entered in Settings (encrypted in the database).</summary>
    Settings,

    /// <summary>ANTHROPIC_API_KEY environment variable of the server.</summary>
    Environment,

    /// <summary>Demo without a key: simulated responses.</summary>
    Simulated
}

/// <summary>AI state: the "Explain" button only appears if <see cref="Available" />.</summary>
public sealed record AiStatusDto
{
    public bool Available { get; init; }
    public bool Enabled { get; init; }
    public AiKeySource Source { get; init; }
}

/// <summary>Claude API key entered in Settings.</summary>
public sealed record AiKeyRequest
{
    public required string Key { get; init; }

    /// <summary>Never the key in a log.</summary>
    public override string ToString() => "AiKeyRequest { Key = *** }";
}

/// <summary>Backup mail template suggested by the AI (Settings): what the person wants, and the current template to rework.</summary>
public sealed record AiMailTemplateRequest
{
    public required string Wish { get; init; }
    public string? Current { get; init; }
}

/// <summary>Suggested HTML template (to review in the preview before saving); refusal: <see cref="Html" /> empty.</summary>
public sealed record AiMailTemplateDto
{
    public string Html { get; init; } = "";
    public bool Refused { get; init; }
}
