using System.Collections;
using System.Reflection;
using Diaspora.Modules.Creator.Domain.Creators;
using Diaspora.Modules.Creator.Domain.Enums;
using Diaspora.Modules.Creator.Domain.Events;
using Diaspora.Modules.Creator.Domain.Grants;
using Diaspora.Modules.Creator.Domain.Identifiers;
using Diaspora.Modules.Creator.Domain.Policies;
using FluentAssertions;
using Xunit;

namespace Diaspora.UnitTests.Creator;

/// <summary>What an erasure asks of the creator programme's aggregates — 22 Dec 2026, PR 5a.</summary>
public sealed class CreatorErasureDomainTests
{
    private const string Erased = "Deleted member";

    private static readonly DateTimeOffset Now = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);

    /// <summary>What an emptied record still says: that there was one, whose it was, and when it was last touched.</summary>
    private static readonly string[] Stays =
    [
        nameof(CreatorProfile.Id), nameof(CreatorProfile.UserId), nameof(CreatorProfile.DisplayName),
        nameof(CreatorProfile.JoinedAt), nameof(CreatorProfile.StatusChangedAt), nameof(CreatorProfile.UpdatedAt),
        nameof(CreatorProfile.Revision), nameof(CreatorProfile.CreatedAt), nameof(CreatorProfile.CreatedBy),
        nameof(CreatorProfile.ModifiedAt), nameof(CreatorProfile.ModifiedBy), nameof(CreatorProfile.DomainEvents)
    ];

    /// <summary>
    /// Read off the type rather than from the list of what is cleared, so that a field somebody adds later has to
    /// be decided about: emptied with the rest, or named above.
    /// </summary>
    [Fact]
    public void An_emptied_profile_says_nothing_in_any_field_but_the_ones_named_here()
    {
        var profile = Profile();
        profile.RefreshIdentity("Ama Mensah", "GB", "ama.m", "https://diaspora.example/ama.jpg", Now);
        profile.UpdateProfile(
            "I write about Leeds.", ["relocation"], ["housing"], ["en"], "https://diaspora.example/leeds.jpg", true, Now);
        profile.RecordActivity(CreatorActivityTypes.GuidePublished, 10, Now);
        profile.AdjustAudience(3, 2, 1, Now);
        profile.ApplyStatus(CreatorStatus.Contributor, CreatorStatus.Contributor, Now);
        profile.ApplyVerificationStanding(isVerified: true, isInReview: true, Now);
        profile.ApplyStanding(isRestricted: true, isSuspended: true, "Sold a guide twice.", Now);
        profile.FlagSharedDevice(Now);

        var fields = typeof(CreatorProfile).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(field => !Stays.Contains(field.Name))
            .ToList();

        fields.Should().HaveCountGreaterThan(15);
        fields.Where(field => IsEmpty(field.GetValue(profile))).Select(field => field.Name)
            .Should().BeEmpty("each is filled in here, or its being empty below would prove nothing");
        profile.HoldsDetails(Erased).Should().BeTrue();

        profile.Forget(Erased, Now);

        fields.Where(field => !IsEmpty(field.GetValue(profile))).Select(field => field.Name).Should().BeEmpty();
        profile.DisplayName.Should().Be(Erased);
        profile.HoldsDetails(Erased).Should().BeFalse("the next run has nothing left to do");
    }

    /// <summary>
    /// The applicant cannot take back an approval themselves, and an erasure has to: the programme is about to pay
    /// somebody who will not be there. What has been paid is a financial record, and is not theirs to withdraw.
    /// </summary>
    [Fact]
    public void An_approval_nothing_was_paid_for_is_withdrawn_and_announced_and_a_paid_one_is_not()
    {
        var reviewer = Guid.NewGuid();
        var grant = CommunityGrant.Define(
            CommunityGrantId.From(Guid.NewGuid()), "newcomers", "Newcomers fund", "For newcomers.", "For members.",
            "community", 100_000, "GBP");
        var application = GrantApplication.Start(
            GrantApplicationId.From(Guid.NewGuid()), grant.Id, Profile().Id, Guid.NewGuid(), Now);
        application.Submit(grant, null, Now).IsSuccess.Should().BeTrue();
        application.Approve(grant, reviewer, 50_000, "A good plan.", Now).IsSuccess.Should().BeTrue();

        application.IsFunded.Should().BeFalse();
        application.Withdraw(Now).IsFailure.Should().BeTrue("the applicant's own way out ends at the decision");
        application.ClearDomainEvents();

        application.WithdrawUnfunded(Now).IsSuccess.Should().BeTrue();

        application.State.Should().Be(GrantApplicationState.Withdrawn);
        application.DomainEvents.OfType<GrantApplicationDecidedDomainEvent>().Should().ContainSingle()
            .Which.Should().Match<GrantApplicationDecidedDomainEvent>(raised =>
                raised.PreviousState == GrantApplicationState.Approved && raised.CurrentState == GrantApplicationState.Withdrawn);

        var paid = GrantApplication.Start(
            GrantApplicationId.From(Guid.NewGuid()), grant.Id, Profile().Id, Guid.NewGuid(), Now);
        paid.Submit(grant, null, Now).IsSuccess.Should().BeTrue();
        paid.Approve(grant, reviewer, 50_000, "A good plan.", Now).IsSuccess.Should().BeTrue();
        paid.Activate("funding:1", Now).IsSuccess.Should().BeTrue();

        paid.IsFunded.Should().BeTrue();
        paid.WithdrawUnfunded(Now).IsFailure.Should().BeTrue();
        paid.State.Should().Be(GrantApplicationState.Active);
    }

    private static CreatorProfile Profile() =>
        CreatorProfile.Open(CreatorId.From(Guid.NewGuid()), Guid.NewGuid(), "Ama Mensah", "GH", Now.AddYears(-1));

    private static bool IsEmpty(object? value) => value switch
    {
        null => true,
        string text => text.Length == 0,
        bool flag => !flag,
        CreatorStatus status => status == CreatorStatus.NotACreator,
        long count => count == 0,
        IEnumerable items => !items.Cast<object>().Any(),
        _ => false
    };
}
