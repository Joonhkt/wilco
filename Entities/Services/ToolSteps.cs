namespace Entities.Services;

/// <summary>Step of a tool assistant (Tools page), in the order they follow one another.</summary>
public enum ToolStepKind
{
    /// <summary>Targeted datacenter.</summary>
    Datacenter,

    /// <summary>Choice of the tool: node to drain, node to bring back, source storage.</summary>
    Choice,

    /// <summary>Second choice, among those offered by the preview: target storage.</summary>
    Target,

    /// <summary>Tool options and parallelism.</summary>
    Options,

    /// <summary>Preview, selection and launch.</summary>
    Preview
}

/// <summary>State of a step on screen.</summary>
public enum ToolStepState
{
    /// <summary>Not reachable yet (an earlier step is not filled in): greyed out.</summary>
    Locked,

    /// <summary>Ouverte.</summary>
    Current,

    /// <summary>Filled in: collapsed into a summary, a click reopens it.</summary>
    Done,

    /// <summary>Reachable but not seen yet (the preview): collapsed, a click opens it.</summary>
    Ready
}

/// <summary>What the assistant knows about the tool and the choices already made.</summary>
/// <param name="HasChoice">The tool asks for a choice (node, source storage).</param>
/// <param name="HasTarget">The tool asks for a second choice (target storage).</param>
/// <param name="Datacenter">Chosen datacenter.</param>
/// <param name="Choice">Choice made.</param>
/// <param name="Target">Second choice made.</param>
public sealed record ToolStepInput(bool HasChoice, bool HasTarget, bool Datacenter, bool Choice, bool Target);

/// <summary>A step as displayed: its number ("Step 2"), its state.</summary>
public sealed record ToolStepView(ToolStepKind Kind, int Number, ToolStepState State);

/// <summary>
///     Tools of the Tools page presented as an assistant (pure core, tested): numbered steps (datacenter, choice, target, options, preview
///     and launch), only one open at a time, filled ones collapsed into a summary, those not reachable yet greyed out. A tool without a
///     choice (Rebalance, Autostart…) skips the choice step; a direct link (?dc=&amp;tool=&amp;choice=) lands on the preview.
/// </summary>
public static class ToolSteps
{
    /// <summary>Steps of the tool, in order.</summary>
    public static IReadOnlyList<ToolStepKind> Kinds(ToolStepInput input)
    {
        var kinds = new List<ToolStepKind> { ToolStepKind.Datacenter };
        if (input.HasChoice)
            kinds.Add(ToolStepKind.Choice);
        if (input.HasChoice && input.HasTarget)
            kinds.Add(ToolStepKind.Target);
        kinds.Add(ToolStepKind.Options);
        kinds.Add(ToolStepKind.Preview);
        return kinds;
    }

    /// <summary>Filled step: datacenter, choice and target chosen; options always are (default values); the preview never (that is where you launch).</summary>
    public static bool Filled(ToolStepKind kind, ToolStepInput input) => kind switch
    {
        ToolStepKind.Datacenter => input.Datacenter,
        ToolStepKind.Choice => input.Choice,
        ToolStepKind.Target => input.Target,
        ToolStepKind.Options => true,
        _ => false
    };

    /// <summary>Reachable step: all the earlier ones are filled in.</summary>
    public static bool Reachable(ToolStepKind kind, ToolStepInput input) =>
        Kinds(input) is var kinds && kinds.Contains(kind) && kinds.TakeWhile(k => k != kind).All(k => Filled(k, input));

    /// <summary>Step open on arrival, direct link included: the first one not filled in; everything filled in → the preview.</summary>
    public static ToolStepKind Initial(ToolStepInput input) => Kinds(input).First(k => !Filled(k, input));

    /// <summary>
    ///     Step open after a choice made in <paramref name="done" />: the next one not filled in; the options if the tool has some to check
    ///     (to look at before the preview), otherwise they are skipped (parallelism can still be changed by reopening the step).
    /// </summary>
    public static ToolStepKind Next(ToolStepKind done, ToolStepInput input, bool hasOptions)
    {
        foreach (var kind in Kinds(input).SkipWhile(k => k != done).Skip(1))
        {
            if (kind == ToolStepKind.Options)
            {
                if (hasOptions)
                    return kind;
                continue;
            }

            if (!Filled(kind, input))
                return kind;
        }

        return ToolStepKind.Preview;
    }

    /// <summary>Step to open: the requested one if it is reachable, otherwise the first one not filled in.</summary>
    public static ToolStepKind Open(ToolStepKind wanted, ToolStepInput input) => Reachable(wanted, input) ? wanted : Initial(input);

    /// <summary>Steps to display, numbered, with their state; <paramref name="open" /> is brought back to a reachable step.</summary>
    public static IReadOnlyList<ToolStepView> Views(ToolStepInput input, ToolStepKind open)
    {
        var current = Open(open, input);
        return Kinds(input).Select((kind, index) => new ToolStepView(kind, index + 1,
                kind == current ? ToolStepState.Current
                : !Reachable(kind, input) ? ToolStepState.Locked
                : Filled(kind, input) ? ToolStepState.Done
                : ToolStepState.Ready))
            .ToList();
    }
}
