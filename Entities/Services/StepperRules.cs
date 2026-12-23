namespace Entities.Services;

/// <summary>
///     + / − arrows of a number field: + goes to the next multiple of the step, − to the previous multiple
///     (8 GB by 5 → 10, then 15; − from 12 → 10), always within the bounds; an empty field starts again from the minimum.
/// </summary>
public static class StepperRules
{
    /// <summary>
    ///     "+" arrow: empty field, <paramref name="start" /> (the announced default value: a shutdown timeout starts from 180 s, not from 0 s which would
    ///     force the stop right away) or the minimum.
    /// </summary>
    public static int Up(int? value, int step, int min, int max, int? start = null)
    {
        if (value is not { } v)
            return Bound(start ?? min, min, max);
        var s = Math.Max(1, step);
        return Bound((FloorDiv(v, s) + 1) * s, min, max);
    }

    /// <summary>"−" arrow: empty field, <paramref name="start" /> or the minimum.</summary>
    public static int Down(int? value, int step, int min, int max, int? start = null)
    {
        if (value is not { } v)
            return Bound(start ?? min, min, max);
        var s = Math.Max(1, step);
        return Bound((FloorDiv(v + s - 1, s) - 1) * s, min, max);
    }

    private static int FloorDiv(int a, int b) => (int)Math.Floor(a / (double)b);

    private static int Bound(int value, int min, int max) => Math.Clamp(value, min, Math.Max(min, max));
}
