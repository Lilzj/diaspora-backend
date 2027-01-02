using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.Modules.CommunityLife.Domain.Organizations;
using Diaspora.Modules.CommunityLife.Domain.Policies;
using Diaspora.Modules.CommunityLife.Domain.ValueObjects;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Xunit;

namespace Diaspora.UnitTests.CommunityLife;

/// <summary>
/// When an organization is away (2 Jan 2027). One answer for everything that asks: whether it takes money, and whether
/// anybody signs up for its events.
/// </summary>
public sealed class OrganizationAwayTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly UserId Somebody = UserId.From(Guid.NewGuid());

    private static readonly Dictionary<string, Action<Organization>> Ways = new()
    {
        ["hidden"] = organization => organization.Hide("A report.", Somebody, Now),
        ["suspended"] = organization => organization.Suspend("A report.", Somebody, Now),
        ["archived"] = organization => organization.Archive(Now, Somebody, "We closed.").IsSuccess.Should().BeTrue(),
        ["deleted"] = organization => organization.MarkDeleted(Now, Somebody.Value.ToString())
    };

    [Theory]
    [InlineData("hidden")]
    [InlineData("suspended")]
    [InlineData("archived")]
    [InlineData("deleted")]
    public void It_is_away_and_takes_no_money(string how)
    {
        var organization = Draft();
        Ways[how](organization);

        organization.IsAway.Should().BeTrue();
        organization.AcceptsPayments.Should().BeFalse();
    }

    [Fact]
    public void A_draft_is_not_away()
    {
        var organization = Draft();

        organization.IsAway.Should().BeFalse();
        organization.AcceptsPayments.Should().BeTrue();
    }

    private static Organization Draft() => Organization.Draft(
        OrganizationId.From(Guid.NewGuid()),
        Somebody,
        OrganizationName.Create("Yaba Nigerian Association").Value,
        CommunityLifeSlug.Create("yaba-nigerian-association").Value,
        CommunityLifeDescription.Create("A community body.").Value,
        "place-of-worship",
        CommunityLifeLocationContext.Create("NG", null, "Lagos").Value,
        Now).Value;
}
