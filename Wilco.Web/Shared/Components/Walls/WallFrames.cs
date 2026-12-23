using Entities.Models;
using Microsoft.AspNetCore.Components;

namespace Wilco.Shared.Components.Walls;

/// <summary>A block in a column handed to the editor template (WallView.Frame): the computed block and its already rendered section.</summary>
public sealed record WallBlockFrame(WallBlockView Block, RenderFragment Body);

/// <summary>Bottom of a column of a page (WallView.ColumnEnd): the slot where a block dropped below the last one falls.</summary>
public sealed record WallColumnSlot(int Page, int Column);
