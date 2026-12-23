namespace Wilco.Api.Services;

/// <summary>"Skip" of a move step, seen by whoever planned it: they note it (the VM stays where it is).</summary>
internal static class JobStepPassNotes
{
    /// <summary>
    ///     Same "Skip", which first calls <paramref name="passed" /> (waiting or running, before settling the VM): the maintenance thus
    ///     knows that a VM stayed on the node by choice, whatever the detail of "Skip".
    /// </summary>
    public static JobStepPass Noting(this JobStepPass pass, Action passed) =>
        pass with
        {
            Where = ct =>
            {
                passed();
                return pass.Where(ct);
            },
            Settle = pass.Settle is { } settle
                ? (context, ct) =>
                {
                    passed();
                    return settle(context, ct);
                }
                : null
        };
}
