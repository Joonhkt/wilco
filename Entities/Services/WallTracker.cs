using Entities.Models;

namespace Entities.Services;

/// <summary>What the wall knows about a faulty machine: since when, trend of its worst measure, has it just come in.</summary>
public sealed record WallTrack(DateTimeOffset Since, WallTrend Trend, bool IsNew);

/// <summary>
///     Memory of a wall between two readings (in memory, lost on restart: "since" then starts again from zero): first sighting of each
///     faulty machine and last value of its worst measure. A first reading never gives "New" (everything would be new at
///     startup); two close readings (several TVs) count as only one. Pure rule: the time is given.
/// </summary>
public sealed class WallTracker
{
    /// <summary>Difference (% points) under which the value is deemed stable: no arrow.</summary>
    public const int Tolerance = 2;

    private sealed class Entry(DateTimeOffset since, int score, bool announce)
    {
        public DateTimeOffset Since { get; } = since;
        public int Score { get; set; } = score;
        public WallTrend Trend { get; set; }
        public bool Announce { get; } = announce;
    }

    private sealed class Scope
    {
        public Dictionary<string, Entry> Entries { get; } = new(StringComparer.Ordinal);
        public DateTimeOffset? LastAt { get; set; }
    }

    private readonly Lock _Lock = new();
    private readonly Dictionary<string, Scope> _Scopes = new(StringComparer.Ordinal);

    /// <summary>
    ///     Reads the state of a machine by key, after taking this reading into account: <paramref name="scores" /> = worst faulty measure
    ///     (0 to 100) of the faulty machines only. <paramref name="newSeconds" />: duration of "New". <paramref name="minGapSeconds" />:
    ///     minimum gap between two readings taken into account.
    /// </summary>
    public IReadOnlyDictionary<string, WallTrack> Observe(string scope, IReadOnlyDictionary<string, int> scores, DateTimeOffset now, int newSeconds, int minGapSeconds)
    {
        lock (_Lock)
        {
            if (!_Scopes.TryGetValue(scope, out var state))
                _Scopes[scope] = state = new Scope();
            var first = state.LastAt is null;
            if (first || now - state.LastAt >= TimeSpan.FromSeconds(minGapSeconds))
            {
                foreach (var key in state.Entries.Keys.Where(k => !scores.ContainsKey(k)).ToList())
                    state.Entries.Remove(key);
                foreach (var (key, score) in scores)
                {
                    if (!state.Entries.TryGetValue(key, out var entry))
                    {
                        state.Entries[key] = new Entry(now, score, !first);
                        continue;
                    }

                    entry.Trend = score >= entry.Score + Tolerance ? WallTrend.Up : score <= entry.Score - Tolerance ? WallTrend.Down : WallTrend.Flat;
                    entry.Score = score;
                }

                state.LastAt = now;
            }

            return scores.Keys.Where(state.Entries.ContainsKey).ToDictionary(k => k,
                k => new WallTrack(state.Entries[k].Since, state.Entries[k].Trend, state.Entries[k].Announce && now - state.Entries[k].Since < TimeSpan.FromSeconds(newSeconds)),
                StringComparer.Ordinal);
        }
    }

    /// <summary>"Since" duration in whole minutes (never negative).</summary>
    public static int Minutes(DateTimeOffset since, DateTimeOffset now) => (int)Math.Max(0, (now - since).TotalMinutes);

    /// <summary>Readable duration: "47 min", "3 h 20", "1 h 02" (hours and minutes from 60 min).</summary>
    public static string Duration(int minutes) => minutes < 60 ? $"{minutes} min" : $"{minutes / 60} h {minutes % 60:00}";
}
