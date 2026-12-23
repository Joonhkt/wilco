using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>Lab usage of a person, as the operations dashboard reads it (environments not deleted).</summary>
/// <param name="Name">Displayed name.</param>
/// <param name="Team">Team (see <see cref="PilotageCalculator.TeamOf" />).</param>
/// <param name="TeamSource">Origin of the team.</param>
/// <param name="Profile">Profile retained for the ranking by role (label), or null.</param>
/// <param name="Environments">Environments of the person.</param>
/// <param name="RamMb">RAM reserved by their environments, in MB.</param>
public sealed record LaboOwnerUsage(string Name, string Team, TeamSource TeamSource, string? Profile, int Environments, long RamMb);

/// <summary>
///     Pure core of the operations dashboard: grouping of lab usage by team and by profile, monthly costs, growth
///     rate (least squares line), date the ceiling is reached, hardware to plan, return on investment. The figures
///     are in GB (1 GB = 1024 MB, like the RAM of the lab templates) and in euros.
/// </summary>
public static class PilotageCalculator
{
    private const double MbPerGb = 1024;
    private const double BytesPerGb = ByteUnits.Gib;
    private const double BytesPerTb = ByteUnits.Tib;

    public static double Gb(long bytes) => bytes / BytesPerGb;

    public static double Tb(long bytes) => bytes / BytesPerTb;

    public static double GbFromMb(long megabytes) => megabytes / MbPerGb;

    /// <summary>
    ///     Team of a person: their group from the Permissions page (the first in alphabetical order), failing that their profile, otherwise "Sans
    ///     équipe".
    /// </summary>
    public static (string Team, TeamSource Source) TeamOf(IEnumerable<string> groups, IEnumerable<string> profiles)
    {
        if (groups.Where(g => !string.IsNullOrWhiteSpace(g)).Order(StringComparer.CurrentCultureIgnoreCase).FirstOrDefault() is { } group)
            return (group, TeamSource.Group);
        return profiles.FirstOrDefault(p => !string.IsNullOrWhiteSpace(p)) is { } profile
            ? (profile, TeamSource.Profile)
            : (Messages.Pilotage_NoTeam, TeamSource.None);
    }

    /// <summary>Usage by team, the biggest consumer first.</summary>
    public static IReadOnlyList<TeamUsageDto> ByTeam(IEnumerable<LaboOwnerUsage> owners, double ramCostPerGb) =>
        owners.GroupBy(o => (o.Team, o.TeamSource))
            .Select(g => Team(g.Key.Team, g.Key.TeamSource, g.ToList(), ramCostPerGb))
            .OrderByDescending(t => t.RamGb).ThenBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

    /// <summary>Usage by profile (role), the biggest consumer first; without a profile: "Sans profil".</summary>
    public static IReadOnlyList<TeamUsageDto> ByProfile(IEnumerable<LaboOwnerUsage> owners, double ramCostPerGb) =>
        owners.GroupBy(o => o.Profile ?? Messages.Pilotage_NoProfile)
            .Select(g => Team(g.Key, g.First().Profile is null ? TeamSource.None : TeamSource.Profile, g.ToList(), ramCostPerGb))
            .OrderByDescending(t => t.RamGb).ThenBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

    /// <summary>The <paramref name="count" /> people who reserve the most RAM (then the most environments).</summary>
    public static IReadOnlyList<UserUsageDto> Top(IEnumerable<LaboOwnerUsage> owners, int count, double ramCostPerGb) =>
        owners.Where(o => o.Environments > 0)
            .OrderByDescending(o => o.RamMb).ThenByDescending(o => o.Environments).ThenBy(o => o.Name, StringComparer.CurrentCultureIgnoreCase)
            .Take(Math.Max(0, count))
            .Select(o => new UserUsageDto
            {
                Name = o.Name, Team = o.Team, Environments = o.Environments, RamGb = Round(GbFromMb(o.RamMb)),
                MonthlyCost = Money(GbFromMb(o.RamMb) * ramCostPerGb)
            }).ToList();

    /// <summary>
    ///     Monthly cost of a datacenter: its RAM and storage, at the monthly unit cost, to the nearest euro (as displayed): the total of
    ///     the infrastructure is the sum of the lines shown (617 € + 1 935 € = 2 552 €, not 2 553 €).
    /// </summary>
    public static double InfraCost(double ramTotalGb, double storageTotalTb, double ramCostPerGb, double storageCostPerTb) =>
        Math.Round(ramTotalGb * ramCostPerGb + storageTotalTb * storageCostPerTb, MidpointRounding.AwayFromZero);

    /// <summary>
    ///     Slope of the least squares line (unit per day) of the points (day, value); null with fewer than two distinct days.
    /// </summary>
    public static double? Slope(IReadOnlyList<(DateOnly Day, double Value)> points)
    {
        if (points.Select(p => p.Day).Distinct().Count() < 2)
            return null;
        var origin = points.Min(p => p.Day).DayNumber;
        var xs = points.Select(p => (double)(p.Day.DayNumber - origin)).ToList();
        var meanX = xs.Average();
        var meanY = points.Average(p => p.Value);
        var sxx = xs.Sum(x => (x - meanX) * (x - meanX));
        var sxy = xs.Zip(points).Sum(p => (p.First - meanX) * (p.Second.Value - meanY));
        return sxx == 0 ? null : sxy / sxx;
    }

    /// <summary>
    ///     Weeks before reaching the ceiling at the rate <paramref name="growthPerDay" /> (GB per day): 0 if already reached, null if the
    ///     RAM does not grow or if the ceiling is unknown.
    /// </summary>
    public static double? WeeksToCeiling(double current, double? ceiling, double? growthPerDay)
    {
        if (ceiling is not { } limit)
            return null;
        if (current >= limit)
            return 0;
        return growthPerDay is > 0 ? (limit - current) / growthPerDay.Value / 7 : null;
    }

    /// <summary>
    ///     Purchase decision: rate of reserved RAM over the last <see cref="PilotageHypothesesDto.ProjectionDays" /> days of
    ///     the history, date the ceiling is reached; for <paramref name="extraPeople" /> more people, the RAM needed (average RAM
    ///     per person today) and the nodes of the typical size to buy, once what remains under the ceiling is consumed.
    /// </summary>
    public static PurchaseDto Purchase(IReadOnlyList<UsageDayDto> history, PilotageLaboRamDto labo, PilotageHypothesesDto hypotheses, int extraPeople,
        DateOnly today)
    {
        var from = today.AddDays(-Math.Max(1, hypotheses.ProjectionDays));
        var window = history.Where(d => d.Day > from && d.Day <= today).Select(d => (d.Day, d.LaboRamGb)).ToList();
        if (window.All(p => p.Day != today))
            window.Add((today, labo.ReservedGb));
        var perDay = Slope(window);
        var weeks = WeeksToCeiling(labo.ReservedGb, labo.CeilingGb, perDay);
        var perPerson = labo.People > 0 ? labo.ReservedGb / labo.People : 0;
        var extra = Math.Max(0, extraPeople) * perPerson;
        var free = Math.Min(extra, labo.RemainingGb ?? 0);
        return new PurchaseDto
        {
            GrowthGbPerWeek = perDay is { } slope ? Round(slope * 7) : null,
            WeeksToCeiling = weeks is { } w ? Math.Round(w, 1) : null,
            CeilingDate = weeks is { } due && due < 520 ? today.AddDays((int)Math.Ceiling(due * 7)) : null,
            HistoryDays = window.Count,
            RamPerPersonGb = Round(perPerson),
            ExtraPeople = Math.Max(0, extraPeople),
            ExtraRamGb = Round(extra),
            FreeGb = Round(free),
            NodesNeeded = NodesFor(extra - free, hypotheses.NodeRamGb),
            NodeRamGb = hypotheses.NodeRamGb
        };
    }

    /// <summary>Nodes of <paramref name="nodeRamGb" /> GB to cover <paramref name="ramGb" /> GB (rounded up to the next node).</summary>
    public static int NodesFor(double ramGb, double nodeRamGb) => ramGb <= 0 || nodeRamGb <= 0 ? 0 : (int)Math.Ceiling(Math.Round(ramGb / nodeRamGb, 6));

    /// <summary>Hours saved by created environments: created × minutes saved ÷ 60.</summary>
    public static double HoursSaved(int created, int minutesPerEnvironment) => created * Math.Max(0, minutesPerEnvironment) / 60d;

    /// <summary>
    ///     Return on investment: environments created over the last 30 days and per month (last 12 months of the history), hours
    ///     saved valued at the hourly cost, compared with <paramref name="laboMonthlyCost" />.
    /// </summary>
    public static RoiDto Roi(IReadOnlyList<UsageDayDto> history, PilotageHypothesesDto hypotheses, double laboMonthlyCost, DateOnly today)
    {
        var created30 = history.Where(d => d.Day > today.AddDays(-30) && d.Day <= today).Sum(d => d.Created);
        var hours30 = HoursSaved(created30, hypotheses.MinutesSavedPerEnvironment);
        var value30 = Money(hours30 * hypotheses.HourlyCost);
        // Twelve full months: from the first day of the month 11 months ago to today, never a partial 13th month.
        var firstMonth = new DateOnly(today.Year, today.Month, 1).AddMonths(-11);
        var months = history.Where(d => d.Day >= firstMonth)
            .GroupBy(d => d.Day.ToString("yyyy-MM", CultureInfo.InvariantCulture))
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g =>
            {
                var created = g.Sum(d => d.Created);
                var hours = HoursSaved(created, hypotheses.MinutesSavedPerEnvironment);
                return new RoiMonthDto { Month = g.Key, Created = created, HoursSaved = Round(hours), ValueSaved = Money(hours * hypotheses.HourlyCost) };
            }).ToList();
        return new RoiDto
        {
            CreatedLast30Days = created30,
            HoursSavedLast30Days = Round(hours30),
            ValueSavedLast30Days = value30,
            LaboMonthlyCost = Money(laboMonthlyCost),
            Ratio = laboMonthlyCost > 0 ? Math.Round(value30 / laboMonthlyCost, 2) : null,
            Months = months
        };
    }

    /// <summary>
    ///     Environments deleted between two snapshots: those of before, plus the created ones, minus those of today (never negative). Without
    ///     a previous snapshot, unknown: 0.
    /// </summary>
    public static int Deleted(int? previousCount, int created, int currentCount) =>
        previousCount is { } before ? Math.Max(0, before + created - currentCount) : 0;

    /// <summary>Amount rounded to the cent.</summary>
    public static double Money(double amount) => Math.Round(amount, 2, MidpointRounding.AwayFromZero);

    /// <summary>Quantity rounded to one decimal.</summary>
    public static double Round(double value) => Math.Round(value, 1, MidpointRounding.AwayFromZero);

    private static TeamUsageDto Team(string name, TeamSource source, IReadOnlyList<LaboOwnerUsage> owners, double ramCostPerGb)
    {
        var ramGb = GbFromMb(owners.Sum(o => o.RamMb));
        return new TeamUsageDto
        {
            Name = name, Source = source, People = owners.Count(o => o.Environments > 0), Environments = owners.Sum(o => o.Environments),
            RamGb = Round(ramGb), MonthlyCost = Money(ramGb * ramCostPerGb)
        };
    }
}
