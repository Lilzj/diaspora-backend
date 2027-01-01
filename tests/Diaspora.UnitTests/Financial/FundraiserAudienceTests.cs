using Diaspora.Contracts.Media.V1;
using Diaspora.Modules.Financial;
using Diaspora.Modules.Financial.Application.Campaigns;
using Diaspora.Modules.Financial.Application.Services;
using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Financial.Domain.Giving;
using Diaspora.Modules.Financial.Domain.Identifiers;
using Diaspora.Modules.Financial.Extensibility.Campaigns;
using Diaspora.Modules.Financial.Options;
using Diaspora.Platform.Authorization;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;
using Diaspora.UnitTests.Common;
using FluentAssertions;
using NSubstitute;
using Xunit;

namespace Diaspora.UnitTests.Financial;

/// <summary>
/// Who may open the pictures on a fundraiser and on its updates, 23 Dec 2026: the people who read them there, and
/// nobody else.
/// <para>
/// A draft, one that staff took down and one whose organiser is leaving are asked about over HTTP, in
/// <c>FundraiserPicturesTests</c> and <c>FinancialHiddenWhileWaitingTests</c>.
/// </para>
/// </summary>
public sealed class FundraiserAudienceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 9, 0, 0, TimeSpan.Zero);
    private static readonly UserId Organizer = UserId.New();
    private static readonly UserId Visitor = UserId.New();
    private static readonly Guid Association = Guid.NewGuid();

    [Theory]
    [InlineData(MediaReferenceRoles.Cover, true)]
    [InlineData(MediaReferenceRoles.Gallery, true)]
    [InlineData(MediaReferenceRoles.Document, false)]
    public async Task A_fundraiser_shows_its_cover_and_its_gallery_and_no_other_file(string role, bool shown) =>
        (await SeesAsync(Visitor, Fundraiser(), role: role)).Should().Be(shown);

    [Fact]
    public async Task Somebody_who_may_not_read_fundraisers_sees_none_of_their_pictures() =>
        (await SeesAsync(Organizer, Fundraiser(), permissions: ["community:posts:read"])).Should().BeFalse();

    [Fact]
    public async Task A_draft_of_an_organisation_shows_its_pictures_to_whoever_raises_money_for_it_now()
    {
        var draft = Fundraiser(published: false, organization: Association);

        (await SeesAsync(Visitor, draft, raisesMoneyFor: Association)).Should().BeTrue();
        (await SeesAsync(Organizer, draft)).Should().BeFalse("they started it, and have left the committee since");
    }

    [Fact]
    public async Task Staff_still_see_the_pictures_of_somebody_who_is_leaving()
    {
        (await SeesAsync(Visitor, Fundraiser(), leaving: Organizer)).Should().BeFalse();
        (await SeesAsync(
                Visitor, Fundraiser(), leaving: Organizer,
                permissions: [FinancialPermissions.GivingRead, FinancialPermissions.GivingManage]))
            .Should().BeTrue("a report can still be looked into");
    }

    /// <summary>The page lists a withdrawn update for whoever runs the fundraiser, and for nobody else.</summary>
    [Fact]
    public async Task An_update_that_was_withdrawn_shows_its_pictures_to_whoever_runs_the_fundraiser()
    {
        var fundraiser = Fundraiser();
        var update = Update(fundraiser);

        (await SeesAsync(Visitor, fundraiser, update)).Should().BeTrue();

        update.Withdraw(Now);
        (await SeesAsync(Visitor, fundraiser, update)).Should().BeFalse();
        (await SeesAsync(Organizer, fundraiser, update)).Should().BeTrue();
    }

    [Fact]
    public async Task A_fundraiser_that_is_gone_shows_nothing()
    {
        (await SeesAsync(Organizer, fundraiser: null)).Should().BeFalse();
        (await SeesAsync(Organizer, fundraiser: null, Update(Fundraiser()))).Should().BeFalse();
    }

    // ── A fundraiser, and somebody who asks ──────────────────────────────────────────────────

    private static Campaign Fundraiser(bool published = true, Guid? organization = null)
    {
        var fundraiser = Campaign.Open(
            CampaignId.New(), Organizer.Value, "Ama Mensah", "A roof before the rains", "The storm took it.",
            "The whole story, at length.", CampaignCategory.Emergency, BeneficiaryType.Member, "Kofi Boateng", "GBP", 2,
            acceptedTerms: true, Now, organization).Value;

        if (published)
        {
            fundraiser.MoveTo(CampaignStatus.PendingReview, Now);
            fundraiser.Publish(
                DonationCause.Open(
                    DonationCauseId.New(), $"cause-{Guid.NewGuid():n}", fundraiser.Title, fundraiser.Summary,
                    BeneficiaryType.Member, fundraiser.BeneficiaryName, "GBP", Now),
                Now);
            fundraiser.IsPubliclyVisible.Should().BeTrue();
        }

        return fundraiser;
    }

    private static CampaignUpdate Update(Campaign fundraiser) =>
        CampaignUpdate.Publish(
            CampaignUpdateId.New(), fundraiser, Organizer.Value, "The beams are up", "The carpenter came.", Now).Value;

    /// <summary>
    /// Whether somebody may open a picture of a fundraiser, or of an update on it, asked the way Media asks. They are an
    /// ordinary member unless the test says otherwise.
    /// </summary>
    private static Task<bool> SeesAsync(
        UserId reader,
        Campaign? fundraiser,
        CampaignUpdate? update = null,
        string role = MediaReferenceRoles.Gallery,
        Guid? raisesMoneyFor = null,
        UserId? leaving = null,
        string[]? permissions = null)
    {
        var caller = Substitute.For<ICurrentUser>();
        caller.UserId.Returns(reader);
        caller.Permissions.Returns(permissions ?? [FinancialPermissions.GivingRead]);

        var organizations = Substitute.For<ICampaignOrganizerAuthority>();
        organizations.CanManageCampaignsAsync(Arg.Any<Guid>(), reader.Value, Arg.Any<CancellationToken>())
            .Returns(call => call.ArgAt<Guid>(0) == raisesMoneyFor);

        var fundraisers = Substitute.For<ICampaignRepository>();
        fundraisers.GetForReadAsync(Arg.Any<CampaignId>(), Arg.Any<CancellationToken>()).Returns(fundraiser);

        var updates = Substitute.For<ICampaignUpdateRepository>();
        updates.GetForReadAsync(Arg.Any<CampaignUpdateId>(), Arg.Any<CancellationToken>()).Returns(update);

        var authorization = new FinancialAuthorizationService(
            caller, Substitute.For<IAuthorizationSubjectAccessor>());
        var access = new CampaignAccessService(
            authorization, organizations, Microsoft.Extensions.Options.Options.Create(new FinancialOptions()));
        var audience = new FundraiserAudience(
            fundraisers,
            access,
            new RestingFundraisers(
                fundraisers,
                organizations,
                new FakeLeavingMembers(leaving is null ? [] : [leaving]),
                authorization));

        IFileAudience asked = update is null
            ? audience
            : new FundraiserUpdateAudience(updates, fundraisers, audience, access);

        return asked.IncludesCallerAsync(Guid.NewGuid(), role);
    }
}
