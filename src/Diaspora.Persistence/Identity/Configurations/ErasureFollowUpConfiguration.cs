using Diaspora.Domain.Identity.Erasure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Diaspora.Persistence.Identity.Configurations;

/// <summary>Maps <see cref="ErasureFollowUp"/>: which erased accounts have to be gone through again, and when.</summary>
public sealed class ErasureFollowUpConfiguration : IEntityTypeConfiguration<ErasureFollowUp>
{
    public void Configure(EntityTypeBuilder<ErasureFollowUp> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.ToTable(IdentitySchema.ErasureFollowUps, IdentitySchema.Name);

        // One of each kind for an account. It also finds an account's own.
        builder.HasKey(followUp => new { followUp.UserId, followUp.Kind });

        builder.Property(followUp => followUp.Kind).HasConversion<string>().HasMaxLength(32);
        builder.Property(followUp => followUp.DueAt).IsRequired();

        // The one question every pass asks, whether or not anything is due.
        builder.HasIndex(followUp => followUp.DueAt).HasDatabaseName("ix_erasure_follow_ups_due");
    }
}
