using Diaspora.Domain.Identity.Agreements;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Diaspora.Persistence.Identity.Configurations;

/// <summary>Maps <see cref="MemberAgreement"/>: which texts a member agreed to. Only ever added to.</summary>
public sealed class MemberAgreementConfiguration : IEntityTypeConfiguration<MemberAgreement>
{
    public void Configure(EntityTypeBuilder<MemberAgreement> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.ToTable(IdentitySchema.Agreements, IdentitySchema.Name);

        builder.HasKey(agreement => agreement.Id);

        // Declared in the domain, not the shared kernel, so the convention that converts the kernel's ids does
        // not reach it.
        builder.Property(agreement => agreement.Id)
            .HasConversion(new StronglyTypedIdValueConverter<MemberAgreementId>());

        builder.Property(agreement => agreement.UserId).IsRequired();
        builder.Property(agreement => agreement.Document).HasMaxLength(MemberAgreement.MaxDocumentLength).IsRequired();
        builder.Property(agreement => agreement.Version).HasMaxLength(MemberAgreement.MaxVersionLength).IsRequired();
        builder.Property(agreement => agreement.Place).HasMaxLength(MemberAgreement.MaxPlaceLength).IsRequired();
        builder.Property(agreement => agreement.AgreedAt).IsRequired();

        // One record of a version per member, which settles two presses at once. It also finds a member's records.
        builder.HasIndex(agreement => new { agreement.UserId, agreement.Document, agreement.Version })
            .IsUnique()
            .HasDatabaseName("ix_agreements_user_document_version");

        builder.Ignore(agreement => agreement.DomainEvents);
    }
}
