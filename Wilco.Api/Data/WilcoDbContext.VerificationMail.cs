using Entities.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Wilco.Api.Data;

/// <summary>Verification code of the mail address in progress (My account): one per local account, kept as a hash only.</summary>
public sealed partial class WilcoDbContext
{
    internal DbSet<EmailVerificationRow> EmailVerifications => Set<EmailVerificationRow>();
}

/// <summary>Address to verify, hash of the code, sending means, end of validity and wrong attempts already made.</summary>
internal sealed class EmailVerificationRow
{
    public required string UserId { get; set; }
    public required string Email { get; set; }
    public required string CodeHash { get; set; }
    public VerificationChannel Channel { get; set; }
    public DateTimeOffset SentAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public int Attempts { get; set; }
}

internal sealed class EmailVerificationRowConfiguration : IEntityTypeConfiguration<EmailVerificationRow>
{
    public void Configure(EntityTypeBuilder<EmailVerificationRow> builder)
    {
        builder.ToTable("email_verifications");
        builder.HasKey(x => x.UserId);
        builder.Property(x => x.UserId).HasMaxLength(40);
        builder.Property(x => x.Email).HasMaxLength(200);
        builder.Property(x => x.CodeHash).HasMaxLength(64);
        builder.Property(x => x.Channel).HasConversion<string>().HasMaxLength(20);
        builder.HasOne<UserRow>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}
