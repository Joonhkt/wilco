using Entities.Resources;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>Maintenance sentences that count VMs: singular and plural follow the language ("1 VM still running", "0 partira" no longer exist).</summary>
public static class MaintenanceCountTexts
{
    /// <summary>"N VMs still running on the node: names. The evacuation is not complete."</summary>
    public static string StillRunning(int count, string node, string names) =>
        F(Words.Of(count, Messages.Maintenance_EvacuationCheck_Left_One, Messages.Maintenance_EvacuationCheck_Left), count, node, names);

    /// <summary>"N VMs under HA still running on the node: names. No HA maintenance while they are there."</summary>
    public static string HaStillRunning(int count, string node, string names) =>
        F(Words.Of(count, Messages.Maintenance_HaLeft_Blocked_One, Messages.Maintenance_HaLeft_Blocked), count, node, names);

    /// <summary>"1 éteinte", "2 éteintes" (in English: "stopped").</summary>
    public static string Stopped(int count) =>
        Words.Format(count, Messages.Maintenance_Count_Stopped_One, Messages.Maintenance_Count_Stopped_Many);

    /// <summary>Title of the list of a node's VMs: "none leaves", "1 will leave", "3 will leave".</summary>
    public static string Leaving(int guests, int moving) =>
        F(moving switch { 0 => Messages.Maintenance_Leaving_None, 1 => Messages.Maintenance_Leaving_One, _ => Messages.Maintenance_Leaving_Many }, guests, moving);
}
