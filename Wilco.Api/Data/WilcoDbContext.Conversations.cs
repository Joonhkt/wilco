using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>History of "Explain": each explanation, its solutions, the "It doesn't work" ones, the action run.</summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<AiConversationRow> AiConversations => Set<AiConversationRow>();
}

/// <summary>
///     An explanation and what follows it, visible to its author only and erased after "ia.conversations.jours". What was sent to the AI
///     and the full log are kept already masked; the target (VM) only serves to reopen the actions on the page.
/// </summary>
internal sealed class AiConversationRow
{
    public long Id { get; set; }
    public required string OwnerId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public required string Subject { get; set; }
    public string? Kind { get; set; }
    public string? DatacenterName { get; set; }
    public string? TargetDatacenterId { get; set; }
    public int? TargetVmId { get; set; }
    public string? TargetName { get; set; }
    public string? TargetNode { get; set; }

    /// <summary>Message sent to the AI (check, type, text), already masked.</summary>
    public required string Sent { get; set; }

    /// <summary>Full masked log, only reused in the text to copy.</summary>
    public string? FullLog { get; set; }

    /// <summary>Offered actions, words separated by commas ("demarrer,debloquer").</summary>
    public required string Actions { get; set; }

    /// <summary>Turns (explanation and solutions), in JSON, the last one at the end.</summary>
    public required string Rounds { get; set; }

    public int Retries { get; set; }
    public string? Gesture { get; set; }
    public string? GestureOutcome { get; set; }
}

internal sealed class AiConversationRowConfiguration : IEntityTypeConfiguration<AiConversationRow>
{
    public void Configure(EntityTypeBuilder<AiConversationRow> builder)
    {
        builder.ToTable("ai_conversations");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).UseIdentityAlwaysColumn();
        builder.Property(x => x.OwnerId).HasMaxLength(100);
        builder.Property(x => x.Subject).HasMaxLength(200);
        builder.Property(x => x.Kind).HasMaxLength(100);
        builder.Property(x => x.DatacenterName).HasMaxLength(200);
        builder.Property(x => x.TargetDatacenterId).HasMaxLength(64);
        builder.Property(x => x.TargetName).HasMaxLength(200);
        builder.Property(x => x.TargetNode).HasMaxLength(63);
        builder.Property(x => x.Actions).HasMaxLength(200);
        builder.Property(x => x.Gesture).HasMaxLength(32);
        builder.Property(x => x.GestureOutcome).HasMaxLength(300);
        // History of a person, from most recent to oldest; purge by date.
        builder.HasIndex(x => new { x.OwnerId, x.CreatedAt });
        builder.HasIndex(x => x.UpdatedAt);
    }
}
