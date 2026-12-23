namespace Entities.Models;

/// <summary>Background read in progress (Services, Docker, web ports): how far along it is, for the task banner.</summary>
/// <param name="Name">"Services", "Docker", "Ports web".</param>
/// <param name="Unit">"VM", "hôtes", empty for a simple count.</param>
/// <param name="Done">Items already read.</param>
/// <param name="Total">Items to read.</param>
public sealed record ReadProgressDto(string Name, string Unit, int Done, int Total);
