using Diaspora.Modules.Recommendations.Domain.Candidates;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Diaspora.Modules.Recommendations.Persistence.Configurations;

/// <summary>Maps whether the check on each publisher stands. One row for each, and it is their profile's key.</summary>
public sealed class PublisherBadgeConfiguration : IEntityTypeConfiguration<PublisherBadge>
{
    public void Configure(EntityTypeBuilder<PublisherBadge> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.ToTable(
            RecommendationPersistenceConstants.PublisherBadgesTable,
            RecommendationsModuleMetadata.Schema);

        builder.HasKey(badge => badge.PublisherId);

        builder.Property(badge => badge.PublisherId).ValueGeneratedNever();

        // Two messages about one publisher can be handled at the same time. The second to save is refused and
        // delivered again, and then it compares itself with the first.
        builder.Property(badge => badge.SaidAt).IsConcurrencyToken();
    }
}
