using Diaspora.Contracts.Providers.V1;
using Diaspora.Modules.Providers.Domain.Availability;
using Diaspora.Modules.Providers.Domain.Enums;
using Diaspora.Modules.Providers.Domain.Identifiers;
using Diaspora.Modules.Providers.Domain.Providers;
using Diaspora.Modules.Providers.Domain.ValueObjects;
using Diaspora.SharedKernel.Identity;
using Diaspora.SharedKernel.Results;
using FluentAssertions;
using Xunit;

namespace Diaspora.UnitTests.Providers;

/// <summary>
/// What a business still says once the person who ran it has gone — 22 Dec 2026, PR 4b. Each detail is a
/// case of its own: a new one that <see cref="Provider.ForgetOwner"/> clears and
/// <see cref="Provider.HoldsDetailsOf"/> does not count would never be reached on a business holding only that.
/// </summary>
public sealed class ProviderErasureTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);

    private static readonly DateOnly Today = new(2026, 12, 22);

    private static readonly UserId Owner = UserId.From(Guid.Parse("00000000-0000-0000-0000-0000000000a1"));

    public static TheoryData<string> Details =>
    [
        "contact", "address", "branch", "area served", "registration", "licence", "check", "away", "hours note", "title",
        "listed"
    ];

    [Theory]
    [MemberData(nameof(Details))]
    public void Each_detail_of_the_owner_is_counted_and_then_cleared(string detail)
    {
        var provider = Bare();
        Add(provider, detail);

        provider.HoldsDetailsOf(Owner).Should().BeTrue($"the {detail} says something about them");

        provider.ForgetOwner(Owner);

        provider.HoldsDetailsOf(Owner).Should().BeFalse();
    }

    [Fact]
    public void A_business_that_says_nothing_about_its_owner_has_nothing_to_clear()
    {
        Bare().HoldsDetailsOf(Owner).Should().BeFalse();
    }

    [Theory]
    [InlineData(ProviderStatus.Draft)]
    [InlineData(ProviderStatus.Active)]
    [InlineData(ProviderStatus.Paused)]
    [InlineData(ProviderStatus.Closed)]
    [InlineData(ProviderStatus.Archived)]
    public void It_is_cleared_in_any_state_and_announces_nothing(ProviderStatus status)
    {
        var provider = Bare();
        Add(provider, "contact");
        Add(provider, "title");
        MoveTo(provider, status);
        provider.ClearDomainEvents();

        provider.ForgetOwner(Owner);

        provider.HoldsDetailsOf(Owner).Should().BeFalse();
        provider.Status.Should().Be(status);
        provider.DomainEvents.Should().BeEmpty();
    }

    [Fact]
    public void What_is_the_business_and_not_the_person_stays()
    {
        var provider = Bare();
        Add(provider, "contact");
        provider.AddService(ProviderServiceId.New(), "Hair braiding").IsSuccess.Should().BeTrue();

        provider.ForgetOwner(Owner);

        provider.Name.Value.Should().NotBeEmpty();
        provider.Services.Should().ContainSingle();
        provider.PrimaryOwnerId.Should().Be(Owner, "a provider always has an owner, and every reader asks who it is");
    }

    /// <summary>
    /// Listed as a person, the page is about them all the way down. Each is a case of its own, so that one
    /// <see cref="Provider.ForgetOwner"/> clears and <see cref="Provider.NamesAPerson"/> does not count is caught.
    /// </summary>
    [Theory]
    [InlineData("name")]
    [InlineData("words")]
    [InlineData("logo")]
    [InlineData("photo")]
    [InlineData("service")]
    [InlineData("tag")]
    public void A_page_listed_as_a_person_forgets_each_thing_that_says_who(string detail)
    {
        var page = ProviderOwnershipTests.Register(ProviderType.Individual);
        page.ForgetOwner(Owner);
        page.NamesAPerson.Should().BeFalse();

        switch (detail)
        {
            case "name":
                page = ProviderOwnershipTests.Register(ProviderType.Individual);
                break;
            case "words":
                page.UpdateProfile(ProviderDescription.Create("I plait hair.").Value, null, null, null, Today).IsSuccess.Should().BeTrue();
                break;
            case "logo":
                page.SetLogoMedia(MediaId.New());
                break;
            case "photo":
                page.AddGalleryItem(ProviderGalleryItem.Create(ProviderGalleryItemId.New(), MediaId.New())).IsSuccess.Should().BeTrue();
                break;
            case "service":
                page.AddService(ProviderServiceId.New(), "Hair braiding").IsSuccess.Should().BeTrue();
                break;
            case "tag":
                page.ReplaceTags([(ProviderTagId.New(), "Efua")]).IsSuccess.Should().BeTrue();
                break;
        }

        page.HoldsDetailsOf(Owner).Should().BeTrue();
        page.ForgetOwner(Owner);

        page.HoldsDetailsOf(Owner).Should().BeFalse();
        page.Name.Value.Should().Be(Provider.ForgottenName);
        page.Slug.Value.Should().Be($"closed-{page.Id.Value:N}", "the old one spelled their name, and two closed pages cannot share one");
    }

    /// <summary>The sentence under a refused check is often about the person, and a badge said who had been checked.</summary>
    [Fact]
    public void Its_checks_go_with_what_a_reviewer_wrote_and_so_does_its_badge()
    {
        var provider = Bare();
        Add(provider, "check");
        provider.ApplyVerificationOutcome(
            ProviderVerificationKind.Business, ProviderVerificationState.Rejected, Now, reason: "The licence was altered.")
            .IsSuccess.Should().BeTrue();
        provider.SubmitVerification(
            ProviderVerificationKind.Organization, ProviderVerificationId.New(), Guid.NewGuid(), UserId.New(), Now)
            .IsSuccess.Should().BeTrue();
        provider.ApplyVerificationOutcome(
            ProviderVerificationKind.Organization, ProviderVerificationState.Verified, Now).IsSuccess.Should().BeTrue();
        provider.VerificationSummary.IsVerified.Should().BeTrue();

        provider.ForgetOwner(Owner);

        provider.Verifications.Should().BeEmpty("whoever on the team had asked for them");
        provider.VerificationSummary.Should().Be(ProviderVerificationSummary.Unverified);
    }

    [Fact]
    public void Nobody_else_on_the_team_loses_their_title()
    {
        var provider = Bare();
        var other = UserId.New();
        provider.AddMember(ProviderMembershipId.New(), other, ProviderRole.Editor, Now, Owner, "Stylist", isPubliclyListed: true)
            .IsSuccess.Should().BeTrue();

        provider.HoldsDetailsOf(Owner).Should().BeFalse("a title of somebody else's says nothing about them");
        provider.ForgetOwner(Owner);

        provider.Members.Single(member => member.UserId == other).Should().Match<ProviderMembership>(member =>
            member.Title == "Stylist" && member.IsPubliclyListed);
    }

    /// <summary>A business that says nothing about its owner yet.</summary>
    private static Provider Bare()
    {
        var provider = ProviderOwnershipTests.Register();
        provider.SetLocation(ProviderLocationContext.None).IsSuccess.Should().BeTrue();

        return provider;
    }

    private static void Add(Provider provider, string detail)
    {
        var added = detail switch
        {
            "contact" => provider.AddContactMethod(
                ProviderContactMethod.Create(ProviderContactMethodId.New(), ContactMethodKind.Phone, "+447700900456").Value),
            "address" => provider.SetLocation(ProviderLocationContext.Create(addressLine: "14 Rye Lane")),
            "branch" => provider.AddLocation(
                ProviderLocation.Create(ProviderLocationId.New(), "Market stall", ProviderLocationContext.None)),
            "area served" => provider.AddServiceArea(
                ProviderServiceArea.ForRadius(ProviderServiceAreaId.New(), 51.47, -0.07, 5).Value),
            "registration" => provider.UpdateOrganization(
                ProviderOrganizationId.New(), null, null, null, null, "TAX-77", isNonProfit: false, null, null),
            "licence" => provider.AddCertification(
                ProviderCertification.Create(ProviderCertificationId.New(), "Food hygiene", "The council").Value),
            "check" => provider.SubmitVerification(
                ProviderVerificationKind.Business, ProviderVerificationId.New(), Guid.NewGuid(), Owner, Now),
            "away" => provider.AddAvailabilityException(
                AvailabilityException.Closure(
                    AvailabilityExceptionId.New(), AvailabilityExceptionKind.Holiday, Today, Today, "My sister's wedding").Value,
                Today),
            "hours note" => provider.ConfigureAvailability(
                AvailabilitySettings.Create(AvailabilityKind.AppointmentOnly, "Europe/London", note: "Ring me after six.")),
            "title" => Describe(provider, "Owner and chef", listed: false),
            "listed" => Describe(provider, title: null, listed: true),
            _ => throw new ArgumentOutOfRangeException(nameof(detail), detail, "No such detail.")
        };

        added.IsSuccess.Should().BeTrue();
    }

    private static Result Describe(Provider provider, string? title, bool listed)
    {
        provider.Members.Single().Describe(title, listed);

        return Result.Success();
    }

    private static void MoveTo(Provider provider, ProviderStatus status)
    {
        if (status == ProviderStatus.Draft)
        {
            return;
        }

        provider.Publish(Now).IsSuccess.Should().BeTrue();

        var moved = status switch
        {
            ProviderStatus.Paused => provider.Pause(Now),
            ProviderStatus.Closed => provider.Close(Now),
            ProviderStatus.Archived => provider.Archive(Now),
            _ => Result.Success()
        };

        moved.IsSuccess.Should().BeTrue();
    }
}
