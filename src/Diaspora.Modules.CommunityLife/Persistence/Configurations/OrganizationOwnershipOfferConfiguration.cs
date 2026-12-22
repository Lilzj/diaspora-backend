using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.Modules.CommunityLife.Domain.Memberships;
using Diaspora.Modules.CommunityLife.Domain.Policies;
using Diaspora.SharedKernel.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Diaspora.Modules.CommunityLife.Persistence.Configurations;

/// <summary>
/// Maps offers to hand an organization over.
/// <para>
/// <b>An organization has one open offer at most, and the filtered index is what says so.</b> Two owners who
/// each ask somebody at the same moment would otherwise both be told that it worked, and whichever member
/// answered second would be refused for no reason they could see.
/// </para>
/// </summary>
public sealed class OrganizationOwnershipOfferConfiguration
    : IEntityTypeConfiguration<OrganizationOwnershipOffer>
{
    public void Configure(EntityTypeBuilder<OrganizationOwnershipOffer> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.ToTable(
            CommunityLifePersistenceConstants.OwnershipOffersTable,
            CommunityLifeModuleMetadata.Schema);

        builder.HasKey(offer => offer.Id);

        builder.Property(offer => offer.Id)
            .HasConversion(CommunityLifeValueConverters.Id<OrganizationOwnershipOfferId>());

        builder.Property(offer => offer.OrganizationId)
            .HasConversion(CommunityLifeValueConverters.Id<OrganizationId>())
            .IsRequired();

        builder.Property(offer => offer.OfferedBy)
            .HasConversion(CommunityLifeValueConverters.Id<UserId>())
            .IsRequired();

        builder.Property(offer => offer.OfferedTo)
            .HasConversion(CommunityLifeValueConverters.Id<UserId>())
            .IsRequired();

        // The concurrency token. Saying yes and taking the offer back both start from Offered, so whichever
        // is saved second matches no row, and an organization cannot change hands on an offer that was
        // taken back.
        builder.Property(offer => offer.Status)
            .HasConversion<string>()
            .HasMaxLength(CommunityLifePersistenceConstants.EnumLength)
            .IsRequired()
            .IsConcurrencyToken();

        builder.Property(offer => offer.Message)
            .HasMaxLength(CommunityLifeLimits.MaxNoteLength);

        builder.Property(offer => offer.DeclineReason)
            .HasMaxLength(CommunityLifeLimits.MaxNoteLength);

        // One open offer for each organization. See the class summary.
        builder.HasIndex(offer => offer.OrganizationId)
            .IsUnique()
            .HasFilter("\"Status\" = 'Offered'")
            .HasDatabaseName("ix_community_life_ownership_offers_open");

        // The last one an organization made, which is the one its page shows.
        builder.HasIndex(offer => new { offer.OrganizationId, offer.OfferedAt })
            .HasDatabaseName("ix_community_life_ownership_offers_latest");

        builder.Ignore(offer => offer.DomainEvents);
    }
}
