using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.Modules.CommunityLife.Domain.Invitations;
using Diaspora.SharedKernel.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Diaspora.Modules.CommunityLife.Persistence.Configurations;

/// <summary>
/// Maps the invitation link.
/// <para>
/// <b>The unique index is on the hash of the code</b>, which is how a link is found when somebody opens it.
/// There is no column for the code itself, so nothing read out of this table opens anything.
/// </para>
/// </summary>
public sealed class OrganizationInvitationLinkConfiguration
    : IEntityTypeConfiguration<OrganizationInvitationLink>
{
    public void Configure(EntityTypeBuilder<OrganizationInvitationLink> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.ToTable(
            CommunityLifePersistenceConstants.InvitationLinksTable,
            CommunityLifeModuleMetadata.Schema);

        builder.HasKey(link => link.Id);

        // What makes a link work once: of two people opening it together, the second to save is refused.
        builder.Property(link => link.Revision).IsConcurrencyToken();

        builder.Property(link => link.Id)
            .HasConversion(CommunityLifeValueConverters.Id<OrganizationInvitationLinkId>());

        builder.Property(link => link.OrganizationId)
            .HasConversion(CommunityLifeValueConverters.Id<OrganizationId>())
            .IsRequired();

        builder.Property(link => link.CodeHash)
            .HasMaxLength(InvitationCode.HashLength)
            .IsRequired();

        builder.Property(link => link.CreatedByUserId)
            .HasConversion(CommunityLifeValueConverters.Id<UserId>())
            .IsRequired();

        builder.Property(link => link.UsedByUserId)
            .HasConversion(CommunityLifeValueConverters.Id<UserId>());

        builder.Property(link => link.Label)
            .HasMaxLength(OrganizationInvitationLink.MaxLabelLength);

        builder.HasIndex(link => link.CodeHash)
            .IsUnique()
            .HasDatabaseName("ix_community_life_invitation_links_code");

        // The administrators' list, and how many an organization made in a day.
        builder.HasIndex(link => new { link.OrganizationId, link.CreatedAt })
            .HasDatabaseName("ix_community_life_invitation_links_organization");

        // What the sweep deletes.
        builder.HasIndex(link => link.ExpiresAt)
            .HasDatabaseName("ix_community_life_invitation_links_expires_at");

        builder.Ignore(link => link.DomainEvents);
    }
}
