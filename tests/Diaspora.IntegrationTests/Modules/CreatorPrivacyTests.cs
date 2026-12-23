using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.Contracts.Community.V1.Events;
using Diaspora.Contracts.Financial.V1.Events;
using Diaspora.Contracts.Guides.V1.Events;
using Diaspora.Contracts.Identity.V1.Events;
using Diaspora.Contracts.Media.V1;
using Diaspora.Domain.Abstractions;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Creator.Application.Referrals;
using Diaspora.Modules.Creator.Domain.Academy;
using Diaspora.Modules.Creator.Domain.Activity;
using Diaspora.Modules.Creator.Domain.Challenges;
using Diaspora.Modules.Creator.Domain.Creators;
using Diaspora.Modules.Creator.Domain.Earnings;
using Diaspora.Modules.Creator.Domain.Enums;
using Diaspora.Modules.Creator.Domain.Grants;
using Diaspora.Modules.Creator.Domain.Identifiers;
using Diaspora.Modules.Creator.Domain.Milestones;
using Diaspora.Modules.Creator.Domain.Policies;
using Diaspora.Modules.Creator.Domain.Recommendations;
using Diaspora.Modules.Creator.Domain.Referrals;
using Diaspora.Modules.Creator.Domain.Rewards;
using Diaspora.Modules.Creator.Domain.Verification;
using Diaspora.Modules.Media.Domain.Assets;
using Diaspora.Modules.Media.Domain.ValueObjects;
using Diaspora.Persistence;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// Account erasure and data export reach the creator programme — 22 Dec 2026, PR 5a.
/// <para>
/// What was paid is kept, because the law asks for it; everything else goes, and the profile those records point at
/// is emptied. It has to stay empty: a registration, a photo, a follow or a donation that arrives afterwards writes
/// nothing on it, and opens no other.
/// </para>
/// </summary>
[Collection(AssortedCollection.Name)]
public sealed class CreatorPrivacyTests : PooledIdentityTestBase
{
    private const string Module = "Creator";
    private const string Erased = "Deleted member";

    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>Data sets the erasure keeps unchanged, which report the same on every run.</summary>
    private static readonly string[] KeptDataSets =
        ["creator earnings", "grants you were paid", "decisions you made on other creators' applications"];

    public CreatorPrivacyTests(CustomWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task What_was_paid_is_kept_and_everything_else_goes_from_an_emptied_profile()
    {
        var world = await SeedAsync();
        var member = world.Member.Id;

        var earnings = await RowsAsync<CreatorEarning>(row => row.UserId == member);
        var before = await ProfileAsync(member);
        before.HoldsDetails(Erased).Should().BeTrue();
        before.Followers.Should().Be(1);
        (await world.Friend.Client.GetAsync($"/api/v1/creators/by-user/{member}")).StatusCode.Should().Be(HttpStatusCode.OK);

        await Factory.DeletionDueAtAsync(member, DateTimeOffset.UtcNow.AddMinutes(-1));
        var preview = await Factory.PreviewModuleAsync(Module, member);

        preview.Outcome("creator profile").Should().Be((ErasureOutcome.Anonymized, 1));
        preview.Outcome("creator earnings").Should().Be((ErasureOutcome.Retained, 2));
        preview.Outcome("grants you were paid").Should().Be((ErasureOutcome.Retained, 2), "one running and one complete");
        preview.Outcome("grant applications").Should().Be((ErasureOutcome.Deleted, 4),
            "a draft, one submitted, one refused and one approved that nothing was paid for");
        preview.Outcome("creator verification").Should().Be((ErasureOutcome.Deleted, 1));
        preview.Outcome("creator activity").Should().Be((ErasureOutcome.Deleted, 1));
        preview.Outcome("milestones").Should().Be((ErasureOutcome.Deleted, 1));
        preview.Outcome("challenges you joined").Should().Be((ErasureOutcome.Deleted, 1));
        preview.Outcome("course progress").Should().Be((ErasureOutcome.Deleted, 1));
        preview.Outcome("course certificates").Should().Be((ErasureOutcome.Deleted, 1));
        preview.Outcome("invitation code").Should().Be((ErasureOutcome.Deleted, 1));
        preview.Outcome("invitations you made").Should().Be((ErasureOutcome.Deleted, 1));
        preview.Outcome("sign-up bonus").Should().Be((ErasureOutcome.Deleted, 1));
        preview.Outcome("rewards you redeemed").Should().Be((ErasureOutcome.Deleted, 1));
        preview.Outcome("suggestions you dismissed").Should().Be((ErasureOutcome.Deleted, 1));
        preview.Outcome("your name on the invitation you joined with").Should().Be((ErasureOutcome.Anonymized, 1));
        preview.Outcome("decisions you made on other creators' applications").Should().Be((ErasureOutcome.Retained, 1));
        preview.Result("creator earnings").Reason.Should().StartWith("Financial records are kept for");
        (await Factory.PreviewAccountErasureAsync(member)).ModulesWithoutErasureProvider.Should().NotContain(Module);

        preview.ShouldMatchErasure(await Factory.EraseModuleAsync(Module, member));

        // Its last step. Until the account is closed, everything of theirs is out of sight whatever became of it.
        await Factory.EraseAccountAsync(member);

        // The profile holds nothing about anybody, and nobody can open it.
        var after = await ProfileAsync(member);
        after.Id.Should().Be(before.Id, "the money points at it");
        after.HoldsDetails(Erased).Should().BeFalse();
        after.DisplayName.Should().Be(Erased);
        after.Should().Match<CreatorProfile>(profile =>
            profile.Handle == null && profile.AvatarUrl == null && profile.CoverImageUrl == null && profile.Bio == null
            && profile.CountryCode == null && profile.StandingReason == null && !profile.IsSharedDeviceFlagged
            && !profile.IsDiscoverable && profile.Followers == 0 && profile.RecognisedActions == 0);
        after.Tags.Should().BeEmpty();
        (await world.Friend.Client.GetAsync($"/api/v1/creators/by-user/{member}")).StatusCode.Should().Be(
            HttpStatusCode.NotFound, "a byline on what others kept of theirs leads to nobody");

        // Everything else is gone.
        (await RowsAsync<CreatorVerificationApplication>(row => row.UserId == member)).Should().BeEmpty();
        (await RowsAsync<CreatorActivityEntry>(row => row.UserId == member)).Should().BeEmpty();
        (await RowsAsync<CreatorMilestoneProgress>(row => row.UserId == member)).Should().BeEmpty();
        (await RowsAsync<CreatorChallengeEnrollment>(row => row.UserId == member)).Should().BeEmpty();
        (await RowsAsync<CreatorLearningProgress>(row => row.UserId == member)).Should().BeEmpty();
        (await RowsAsync<CreatorCertificate>(row => row.UserId == member)).Should().BeEmpty();
        (await RowsAsync<CreatorReferralCode>(row => row.UserId == member)).Should().BeEmpty();
        (await RowsAsync<CreatorReferral>(row => row.ReferrerUserId == member || row.InviteeUserId == member)).Should().BeEmpty();
        (await RowsAsync<SignupBonus>(row => row.UserId == member)).Should().BeEmpty();
        (await RowsAsync<CreatorRewardRedemption>(row => row.UserId == member)).Should().BeEmpty();
        (await RowsAsync<CreatorRecommendationDismissal>(row => row.UserId == member)).Should().BeEmpty();

        // But for the money, whole.
        (await RowsAsync<CreatorEarning>(row => row.UserId == member)).Should().BeEquivalentTo(earnings);
        var funded = await RowsAsync<GrantApplication>(row => row.ApplicantUserId == member);
        funded.Select(row => row.State).Should().BeEquivalentTo([GrantApplicationState.Active, GrantApplicationState.Completed]);
        funded.Should().OnlyContain(row => row.AwardedMinorUnits == 50_000 && row.FundingReference != null && row.Decisions.Count > 0);

        // Whoever invited them keeps the invitation, and no longer sees who it was.
        var invitation = (await RowsAsync<CreatorReferral>(row => row.ReferrerUserId == world.Referrer.Id)).Should().ContainSingle().Subject;
        invitation.InviteeLabel.Should().Be(Erased);
        invitation.InviteeUserId.Should().BeNull();
        invitation.State.Should().Be(ReferralState.Pending);

        // The other members' own are untouched.
        (await ProfileAsync(world.Friend.Id)).HoldsDetails(Erased).Should().BeTrue();
        (await RowsAsync<GrantApplication>(row => row.ApplicantUserId == world.Friend.Id)).Should().ContainSingle();
        (await RowsAsync<SignupBonus>(row => row.UserId == world.Friend.Id)).Should().ContainSingle();

        // The programme heard of what was taken back: the draft, the one submitted, and the approval nobody had paid.
        (await Factory.PendingOutboxAsync("Diaspora.Contracts.Creator.V1.Events.GrantApplicationDecidedIntegrationEvent"))
            .Count(message => message.Payload.Contains(member.ToString(), StringComparison.OrdinalIgnoreCase))
            .Should().Be(3);

        var again = await Factory.EraseModuleAsync(Module, member);
        again.Where(result => !KeptDataSets.Contains(result.DataSet)).ToList().ShouldHoldNothing();
        again.Where(result => KeptDataSets.Contains(result.DataSet))
            .Should().OnlyContain(result => result.Outcome == ErasureOutcome.Retained && result.Reason != null);
    }

    /// <summary>
    /// An application that was never paid goes, and what was attached to it goes too: the stored files, not only the
    /// rows that name them. One that was paid stays whole.
    /// </summary>
    [Fact]
    public async Task What_was_attached_to_an_application_goes_or_stays_with_it()
    {
        var member = await PersonAsync();
        await Factory.DrainOutboxAsync();

        var refused = await member.Client.UploadAsync();
        var paid = await member.Client.UploadAsync();
        var refusedFile = await Factory.FilesAsync(refused);
        var paidFile = await Factory.FilesAsync(paid);

        await WithContextAsync(async db =>
        {
            var profile = await db.Set<CreatorProfile>().SingleAsync(row => row.UserId == member.Id);

            foreach (var (state, attached) in new[]
                     {
                         (GrantApplicationState.Rejected, refused), (GrantApplicationState.Active, paid)
                     })
            {
                var grant = Grant();
                var application = Application(grant, profile, state, reviewer: Guid.NewGuid());
                var upload = await db.Set<MediaAsset>().SingleAsync(asset => asset.Id == MediaId.From(attached));

                upload.AttachTo(
                        MediaOwner.Create(MediaOwnerType.GrantApplication, application.Id.Value),
                        MediaReferenceRoles.Attachment)
                    .IsSuccess.Should().BeTrue();
                db.AddRange(grant, application);
            }
        });

        await Factory.DeletionDueAtAsync(member.Id, DateTimeOffset.UtcNow.AddMinutes(-1));
        await Factory.EraseModuleAsync(Module, member.Id);
        await Factory.EraseModuleAsync("Media", member.Id);

        (await Factory.StoredAsync(refusedFile)).Should().Be(0);
        (await RowsAsync<MediaAsset>(asset => asset.Id == MediaId.From(refused))).Should().BeEmpty();
        (await Factory.StoredAsync(paidFile)).Should().Be(1, "it belongs to a record of a payment");
    }

    /// <summary>
    /// Every event that writes about a member in this module, delivered while the erasure is still running
    /// elsewhere — the deletion is due and the account not yet anonymised — and again once it is over.
    /// </summary>
    [Fact]
    public async Task Nothing_that_arrives_during_or_after_the_erasure_writes_on_the_emptied_profile()
    {
        var world = await SeedAsync();
        var member = world.Member.Id;

        await Factory.DeletionDueAtAsync(member, DateTimeOffset.UtcNow.AddMinutes(-1));
        await Factory.EraseModuleAsync(Module, member);
        await Factory.DrainOutboxAsync();

        var emptied = await ProfileAsync(member);
        var earnings = await RowsAsync<CreatorEarning>(row => row.UserId == member);
        var followed = (await ProfileAsync(world.Friend.Id)).Followers;
        var following = (await ProfileAsync(world.Friend.Id)).Following;

        await PublishEverythingAboutAsync(world);

        await ExpectNothingWrittenAsync();
        (await ProfileAsync(world.Friend.Id)).Followers.Should().Be(followed, "the follow of them was made and taken back");
        (await ProfileAsync(world.Friend.Id)).Following.Should().Be(following - 1,
            "somebody who stops following a member who has gone still follows one fewer");

        // And once the account itself is gone.
        await Factory.EraseAccountAsync(member);
        await PublishEverythingAboutAsync(world);

        await ExpectNothingWrittenAsync();

        async Task ExpectNothingWrittenAsync()
        {
            var profile = await ProfileAsync(member);
            profile.HoldsDetails(Erased).Should().BeFalse();
            profile.Revision.Should().Be(emptied.Revision, "nothing touched it at all");
            (await RowsAsync<CreatorEarning>(row => row.UserId == member)).Should().HaveCount(earnings.Count, "new money is refused");
            (await RowsAsync<SignupBonus>(row => row.UserId == member)).Should().BeEmpty();
            (await RowsAsync<CreatorActivityEntry>(row => row.UserId == member)).Should().BeEmpty();
            (await RowsAsync<CreatorReferral>(row => row.InviteeUserId == member)).Should().BeEmpty();
        }
    }

    /// <summary>
    /// The registration consumer opens a profile for a member who has none, under the name they registered with. For
    /// one who has been erased it opens none, wherever the emptied one went.
    /// </summary>
    [Fact]
    public async Task A_registration_delivered_again_opens_no_creator_profile()
    {
        var gone = await PersonAsync();
        var living = await PersonAsync();
        await Factory.DrainOutboxAsync();
        await Factory.EraseAccountAsync(gone.Id);

        await WithContextAsync(async db =>
        {
            foreach (var id in new[] { gone.Id, living.Id })
            {
                db.RemoveRange(await db.Set<CreatorProfile>().Where(row => row.UserId == id).ToListAsync());
                db.RemoveRange(await db.Set<SignupBonus>().Where(row => row.UserId == id).ToListAsync());
            }
        });

        await Factory.PublishFactsAsync(Registration(gone.Id), Registration(living.Id));
        await Factory.DrainOutboxAsync();

        (await RowsAsync<CreatorProfile>(row => row.UserId == living.Id)).Should().ContainSingle("the registration was delivered");
        (await RowsAsync<CreatorProfile>(row => row.UserId == gone.Id)).Should().BeEmpty();
        (await RowsAsync<SignupBonus>(row => row.UserId == gone.Id)).Should().BeEmpty();
    }

    [Fact]
    public async Task Export_gives_back_the_programme_and_names_nobody_else()
    {
        var world = await SeedAsync();

        var sections = await Factory.ExportModuleAsync(Module, world.Member.Id);

        var profile = sections.Records("creator profile").Should().ContainSingle().Subject;
        profile["bio"].Should().Be("I write about moving to Leeds.");
        profile["followers"].Should().Be(1L);
        sections.Records("creator earnings").Should().HaveCount(2).And.OnlyContain(record =>
            Equals(record["amountMinorUnits"], 700L) && Equals(record["grossMinorUnits"], 1000L) && Equals(record["currency"], "GBP"));
        sections.Records("grants").Should().HaveCount(6);
        sections.Records("grants").Single(record => Equals(record["state"], "Active"))["awardedMinorUnits"].Should().Be(50_000L);
        var verification = sections.Records("creator verification").Should().ContainSingle().Subject;
        verification["note"].Should().Be("I have written for two years.");
        verification["appealReason"].Should().Be("I have published three more.");
        sections.Records("milestones").Should().ContainSingle();
        sections.Records("challenges you joined").Should().ContainSingle().Which["challenge"].Should().Be("Write for Leeds");
        sections.Records("course progress").Should().ContainSingle();
        sections.Records("course certificates").Should().ContainSingle().Which["name"].Should().Be("Ama Mensah");
        sections.Records("invitation code").Should().ContainSingle();
        sections.Records("invitations you made").Should().ContainSingle();
        sections.Records("your name on the invitation you joined with").Should().ContainSingle().Which["shownAs"].Should().NotBeNull();
        sections.Records("sign-up bonus").Should().ContainSingle();
        sections.Records("rewards you redeemed").Should().ContainSingle();
        sections.Records("suggestions you dismissed").Should().ContainSingle();

        sections.Where(section => section.WithheldReason != null).Select(section => section.DataSet)
            .Should().Equal("checks for accounts sharing a device", "who reviewed your applications");

        sections.AllValues().Should().NotContain(value =>
            value.Contains(world.Friend.Id.ToString(), StringComparison.OrdinalIgnoreCase)
            || value.Contains(world.Referrer.Id.ToString(), StringComparison.OrdinalIgnoreCase)
            || value.Contains(world.Reviewer.ToString(), StringComparison.OrdinalIgnoreCase));
        sections.AllKeys().Should().NotContain(key =>
            key.Contains("device", StringComparison.OrdinalIgnoreCase)
            || key.Contains("reviewer", StringComparison.OrdinalIgnoreCase)
            || key.Contains("actor", StringComparison.OrdinalIgnoreCase)
            || key.Contains("invitee", StringComparison.OrdinalIgnoreCase));

        (await Factory.ExportAccountAsync(world.Member.Id)).ModulesWithoutExportProvider.Should().NotContain(Module);
    }

    // ── What arrives late ────────────────────────────────────────────────────────────────────

    /// <summary>One of every event this module writes about a member for.</summary>
    private async Task PublishEverythingAboutAsync(World world)
    {
        var member = world.Member.Id;

        await Factory.PublishFactsAsync(
            Registration(member),
            new UserAvatarChangedIntegrationEvent { UserId = member, AvatarUrl = "https://diaspora.example/me.jpg" },
            new AccountDeviceSharedIntegrationEvent { UserId = member, OtherAccounts = 2, DetectedAt = Now },
            new RewardConversionHoldLiftedIntegrationEvent { MemberUserId = member, LiftedAt = Now },
            new CommunityFollowCreatedIntegrationEvent { FollowerId = Guid.NewGuid(), TargetType = "member", TargetId = member },
            new CommunityFollowRemovedIntegrationEvent { FollowerId = world.Friend.Id, TargetType = "member", TargetId = member },
            new CommunityFollowCreatedIntegrationEvent { FollowerId = member, TargetType = "member", TargetId = world.Friend.Id },
            new CommunityFollowRemovedIntegrationEvent { FollowerId = member, TargetType = "member", TargetId = world.Friend.Id },
            new DonationCompletedIntegrationEvent
            {
                DonationId = Guid.NewGuid(),
                IsAnonymous = true,
                BeneficiaryType = "Member",
                BeneficiaryId = member,
                AmountMinorUnits = 5_000,
                Currency = "GBP",
                ReceiptReference = $"R-{Guid.NewGuid():N}",
                CompletedAt = Now
            },
            new GuidePublishedIntegrationEvent
            {
                GuideId = Guid.NewGuid(),
                Slug = $"moving-to-leeds-{Guid.NewGuid():N}",
                Title = "Moving to Leeds",
                CategoryKey = "relocation",
                Tags = [],
                CountryCode = "GB",
                Language = "en",
                AuthorId = member,
                Version = 1,
                IsFirstPublication = true,
                PublishedAt = Now
            });

        await Factory.DrainOutboxAsync();
    }

    /// <summary>
    /// An earning takes as long to clear as an erasure takes to come due, so one made during the wait would
    /// still be on its way when the account went, and nothing pays somebody who has gone.
    /// </summary>
    [Fact]
    public async Task Earnings_still_on_their_way_refuse_the_deletion_until_they_reach_the_wallet()
    {
        var world = await SeedAsync();

        (await RefusedByEarningsAsync(world.Member.Id)).Should().BeTrue();
        (await RefusedByEarningsAsync(world.Referrer.Id)).Should().BeFalse("somebody else's earnings are not theirs");

        await WithContextAsync(async db =>
            (await db.Set<CreatorEarning>().Where(earning => earning.UserId == world.Member.Id).ToListAsync())
                .ForEach(earning => earning.MakeAvailable(DateTimeOffset.UtcNow)));

        (await RefusedByEarningsAsync(world.Member.Id)).Should().BeFalse("it is in the wallet now, which asks for itself");
    }

    private async Task<bool> RefusedByEarningsAsync(Guid member)
    {
        using var scope = Factory.Services.CreateScope();

        return (await scope.ServiceProvider.GetRequiredService<IAccountDeletionBlockerService>().FindAsync(member))
            .Any(blocker => blocker.Kind == AccountDeletionBlockerKind.PendingEarnings);
    }

    private static UserRegisteredIntegrationEvent Registration(Guid member) => new()
    {
        UserId = member,
        FullName = "Ama Mensah",
        Nationality = "GH",
        CountryOfResidence = "GB",
        PreferredLanguage = "en"
    };

    // ── Seeding ──────────────────────────────────────────────────────────────────────────────

    private sealed record Person(Guid Id, HttpClient Client);

    private sealed record World(Person Member, Person Friend, Person Referrer, Guid Reviewer);

    /// <summary>
    /// A member who joined with one member's invitation, invited another, and has one of everything the programme
    /// keeps; the money and the grants through the domain, whose states take staff and thirty days to reach.
    /// </summary>
    private async Task<World> SeedAsync()
    {
        var referrer = await PersonAsync();
        await Factory.DrainOutboxAsync();
        var member = await PersonAsync(await CodeOfAsync(referrer.Id));
        await Factory.DrainOutboxAsync();
        var friend = await PersonAsync(await CodeOfAsync(member.Id));
        await Factory.DrainOutboxAsync();

        (await member.Client.PutAsJsonAsync("/api/v1/creators/me", new
        {
            bio = "I write about moving to Leeds.",
            categories = new[] { "relocation" },
            expertise = new[] { "housing" }
        }, JsonOptions)).EnsureSuccessStatusCode();
        await Factory.PublishFactsAsync(
            new CommunityFollowCreatedIntegrationEvent { FollowerId = friend.Id, TargetType = "member", TargetId = member.Id });
        await Factory.DrainOutboxAsync();

        var reviewer = Guid.NewGuid();

        await WithContextAsync(async db =>
        {
            var profile = await db.Set<CreatorProfile>().SingleAsync(row => row.UserId == member.Id);
            var friends = await db.Set<CreatorProfile>().SingleAsync(row => row.UserId == friend.Id);
            profile.ChangeAvatar("https://diaspora.example/ama.jpg", Now);
            profile.ChangeCoverImage("https://diaspora.example/leeds.jpg", Now);
            profile.FlagSharedDevice(Now);

            db.AddRange(Earning(profile), Earning(profile));

            foreach (var state in new[]
                     {
                         GrantApplicationState.Draft, GrantApplicationState.Submitted, GrantApplicationState.Rejected,
                         GrantApplicationState.Approved, GrantApplicationState.Active, GrantApplicationState.Completed
                     })
            {
                var grant = Grant();
                db.AddRange(grant, Application(grant, profile, state, reviewer));
            }

            // One of the friend's, which the member began to review as staff.
            var theirs = Grant();
            var application = Application(theirs, friends, GrantApplicationState.Submitted, reviewer);
            application.BeginReview(member.Id, Now).IsSuccess.Should().BeTrue();
            db.AddRange(theirs, application);

            var verification = CreatorVerificationApplication.Start(
                CreatorVerificationApplicationId.From(Guid.NewGuid()), profile.Id, member.Id, Now);
            verification.AttachEvidence(Guid.NewGuid(), "portfolio", "My column", Now).IsSuccess.Should().BeTrue();
            verification.Submit([], [], "I have written for two years.", null, Now).IsSuccess.Should().BeTrue();
            verification.BeginReview(reviewer, Now).IsSuccess.Should().BeTrue();
            verification.Reject(reviewer, "Too few pieces so far.", Now).IsSuccess.Should().BeTrue();
            verification.Appeal("I have published three more.", Now).IsSuccess.Should().BeTrue();
            db.Add(verification);

            db.Add(CreatorActivityEntry.Record(
                CreatorActivityEntryId.From(Guid.NewGuid()), profile.Id, member.Id, CreatorActivityTypes.GuidePublished, 10,
                $"seeded:{Guid.NewGuid():N}", Now, "guide", Guid.NewGuid(), "GB", null));

            var milestone = CreatorMilestoneDefinition.Define(
                CreatorMilestoneId.From(Guid.NewGuid()), $"seeded-{Guid.NewGuid():N}", "First guide", "Publish one.", 1, "50 points", 50, 1);
            var challenge = CreatorChallenge.Define(
                CreatorChallengeId.From(Guid.NewGuid()), $"seeded-{Guid.NewGuid():N}", "Write for Leeds", "Three guides.",
                Now.AddDays(-1), Now.AddDays(20), "100 points", 100);
            var course = AcademyCourse.Define(
                AcademyCourseId.From(Guid.NewGuid()), $"seeded-{Guid.NewGuid():N}", "Writing a guide", "How to.", default, 20, 1);
            var reward = CreatorRewardDefinition.Define(
                CreatorRewardId.From(Guid.NewGuid()), $"seeded-{Guid.NewGuid():N}", "A boost", "For a week.", 100, 1);
            db.AddRange(milestone, challenge, course, reward);

            db.Add(CreatorMilestoneProgress.Begin(
                CreatorMilestoneProgressId.From(Guid.NewGuid()), profile.Id, member.Id, milestone, Now));
            db.Add(CreatorChallengeEnrollment.Join(
                CreatorChallengeEnrollmentId.From(Guid.NewGuid()), challenge, profile.Id, member.Id, null, Now));
            db.Add(CreatorLearningProgress.Begin(
                CreatorLearningProgressId.From(Guid.NewGuid()), profile.Id, member.Id, course, Now));
            db.Add(CreatorCertificate.Issue(
                CreatorCertificateId.From(Guid.NewGuid()), profile.Id, member.Id, course, "Ama Mensah", $"C-{Guid.NewGuid():N}", Now));
            db.Add(CreatorRewardRedemption.Open(
                CreatorRewardRedemptionId.From(Guid.NewGuid()), reward, profile.Id, member.Id, $"debit:{Guid.NewGuid():N}", null, Now));
            db.Add(CreatorRecommendationDismissal.Record(
                CreatorRecommendationDismissalId.From(Guid.NewGuid()), member.Id, "write-a-guide", Now));
        });

        await Factory.DrainOutboxAsync();

        return new World(member, friend, referrer, reviewer);
    }

    private static CreatorEarning Earning(CreatorProfile profile) =>
        CreatorEarning.Record(
            profile.Id, profile.UserId, CreatorEarningSource.Donation, 700, 1000, "GBP", 2,
            $"donation.completed:{Guid.NewGuid():N}", "campaign", Guid.NewGuid(), null, Now.AddDays(-3)).Value;

    private static CommunityGrant Grant() =>
        CommunityGrant.Define(
            CommunityGrantId.From(Guid.NewGuid()), $"seeded-{Guid.NewGuid():N}", "Newcomers fund", "For newcomers.",
            "For members running something for other members.", "community", 100_000, "GBP");

    /// <summary>An application taken as far as <paramref name="state"/>, through every step before it.</summary>
    private static GrantApplication Application(
        CommunityGrant grant, CreatorProfile applicant, GrantApplicationState state, Guid reviewer)
    {
        var application = GrantApplication.Start(
            GrantApplicationId.From(Guid.NewGuid()), grant.Id, applicant.Id, applicant.UserId, Now);

        if (state == GrantApplicationState.Draft)
        {
            return application;
        }

        application.Submit(grant, null, Now).IsSuccess.Should().BeTrue();

        if (state == GrantApplicationState.Submitted)
        {
            return application;
        }

        if (state == GrantApplicationState.Rejected)
        {
            application.Reject(reviewer, "Not this round.", Now).IsSuccess.Should().BeTrue();

            return application;
        }

        application.Approve(grant, reviewer, 50_000, "A good plan.", Now).IsSuccess.Should().BeTrue();

        if (state == GrantApplicationState.Approved)
        {
            return application;
        }

        application.Activate($"funding:{Guid.NewGuid():N}", Now).IsSuccess.Should().BeTrue();

        if (state == GrantApplicationState.Completed)
        {
            application.Complete(reviewer, Now).IsSuccess.Should().BeTrue();
        }

        return application;
    }

    private async Task<string> CodeOfAsync(Guid member)
    {
        using var scope = Factory.Services.CreateScope();

        var db = scope.ServiceProvider.GetRequiredService<DiasporaDbContext>();
        var profile = await db.Set<CreatorProfile>().SingleAsync(row => row.UserId == member);
        var code = await scope.ServiceProvider.GetRequiredService<ReferralQualificationService>().EnsureCodeAsync(profile);
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();

        return code.Code;
    }

    private async Task<Person> PersonAsync(string? referralCode = null)
    {
        var (_, auth) = await RegisterVerifiedMemberAsync(referralCode: referralCode);

        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.Tokens.AccessToken);

        return new Person(auth.User.Id, client);
    }

    private async Task WithContextAsync(Func<DiasporaDbContext, Task> change)
    {
        using var scope = Factory.Services.CreateScope();

        await change(scope.ServiceProvider.GetRequiredService<DiasporaDbContext>());
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
    }

    private async Task<CreatorProfile> ProfileAsync(Guid member) =>
        (await RowsAsync<CreatorProfile>(row => row.UserId == member)).Should().ContainSingle().Subject;

    private Task<List<T>> RowsAsync<T>(System.Linq.Expressions.Expression<Func<T, bool>> which)
        where T : class =>
        Factory.ReadAsync(db => db.Set<T>().IgnoreQueryFilters().AsNoTracking().Where(which).ToListAsync());
}
