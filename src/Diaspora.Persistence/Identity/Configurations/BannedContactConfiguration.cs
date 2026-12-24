using Diaspora.Domain.Identity.Erasure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Diaspora.Persistence.Identity.Configurations;

/// <summary>
/// Maps <see cref="BannedContact"/>: the addresses and numbers nobody may open an account with for now.
/// <para>
/// No account is named here, and there is deliberately no column for one.
/// </para>
/// </summary>
public sealed class BannedContactConfiguration : IEntityTypeConfiguration<BannedContact>
{
    public void Configure(EntityTypeBuilder<BannedContact> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.ToTable(IdentitySchema.BannedContacts, IdentitySchema.Name);

        builder.HasKey(contact => contact.Fingerprint);

        builder.Property(contact => contact.Fingerprint).HasMaxLength(BannedContact.FingerprintLength);
        builder.Property(contact => contact.Kind).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(contact => contact.EndsOn).IsRequired();
    }
}
