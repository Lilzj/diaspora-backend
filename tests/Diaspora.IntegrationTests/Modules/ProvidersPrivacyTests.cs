using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.Contracts.Providers.V1;
using Diaspora.Contracts.Providers.V1.Events;
using Diaspora.Contracts.Trust.V1.Events;
using Diaspora.Domain.Abstractions;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Media.Domain.Assets;
using Diaspora.Modules.Providers.Application.Services;
using Diaspora.Modules.Providers.Domain.Availability;
using Diaspora.Modules.Providers.Domain.Enums;
using Diaspora.Modules.Providers.Domain.Identifiers;
using Diaspora.Modules.Providers.Domain.Providers;
using Diaspora.Modules.Providers.Domain.Reviews;
using Diaspora.Modules.Providers.Domain.ValueObjects;
using Diaspora.Persistence;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// Account erasure and data export reach the business directory — 22 Dec 2026, PR 4b.
/// <para>
/// What the member wrote about businesses goes, and each rating is counted again without them. A business only
/// they ran closes with nothing left on it that reaches them or that a reviewer wrote about its checks, and other
/// people's reviews of it still read. One other people help run is not theirs to close, so the account cannot be
/// deleted until somebody else owns it.
/// </para>
/// </summary>
[Collection(AssortedCollection.Name)]
public sealed class ProvidersPrivacyTests : PooledIdentityTestBase
{
    private const string Module = "Providers";
    private const string Root = "/api/v1/providers";
    private const string Phone = "+447700900456";
    private const string Address = "14 Rye Lane";

    private static readonly byte[] OnePixelPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>Data sets the erasure keeps unchanged, which report the same on every run.</summary>
    private static readonly string[] KeptDataSets =
    [
        "businesses only you ran", "businesses you own that other people help run", "businesses under review",
        "replies you wrote to business reviews", "business verifications you asked for"
    ];

    public ProvidersPrivacyTests(CustomWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task Erasure_takes_what_the_member_wrote_and_closes_what_only_they_ran()
    {
        var world = await SeedAsync();
        var member = UserId.From(world.Member.Id);

        var before = await BusinessAsync(world.Reviewed);
        before.ReviewSummary.TotalReviews.Should().Be(2);
        before.ReviewSummary.Average.Should().Be(4d);
        before.Statistics.RecommendationCount.Should().Be(2);

        var preview = await Factory.PreviewModuleAsync(Module, world.Member.Id);

        preview.Outcome("business reviews you wrote").Should().Be((ErasureOutcome.Deleted, 2), "one of them they had deleted before");
        preview.Outcome("business recommendations you gave").Should().Be((ErasureOutcome.Deleted, 1));
        preview.Outcome("business teams you belonged to").Should().Be((ErasureOutcome.Deleted, 1));
        preview.Outcome("businesses only you ran").Should().Be((ErasureOutcome.Retained, 2), "the open one and the one never published");
        preview.Outcome("your details on businesses only you ran").Should().Be((ErasureOutcome.Anonymized, 2));
        preview.Outcome("businesses you own that other people help run").Should().Be((ErasureOutcome.NothingHeld, 0));
        preview.Outcome("businesses under review").Should().Be((ErasureOutcome.NothingHeld, 0));
        preview.Outcome("replies you wrote to business reviews").Should().Be((ErasureOutcome.Retained, 1));
        preview.Outcome("business verifications you asked for")
            .Should().Be((ErasureOutcome.NothingHeld, 0), "the one they asked for goes with what it was about");

        (await BusinessAsync(world.Own)).VerificationSummary.IsVerified.Should().BeTrue();

        preview.Should().OnlyContain(result => result.Outcome != ErasureOutcome.Retained
            || !string.IsNullOrWhiteSpace(result.Reason), "a retained set always says why");

        preview.ShouldMatchErasure(await Factory.EraseModuleAsync(Module, world.Member.Id));

        // Their words are gone, deleted ones included, and the business is rated by who is left.
        (await Factory.ReadAsync(db => db.Set<ProviderReview>().IgnoreQueryFilters().CountAsync(row => row.ReviewerId == member)))
            .Should().Be(0);
        (await Factory.ReadAsync(db => db.Set<ProviderRecommendation>().IgnoreQueryFilters().CountAsync(row => row.RecommenderId == member)))
            .Should().Be(0);

        var reviewed = await BusinessAsync(world.Reviewed);
        reviewed.ReviewSummary.TotalReviews.Should().Be(1);
        reviewed.ReviewSummary.Average.Should().Be(3d, "the other reviewer gave it three");
        reviewed.Statistics.RecommendationCount.Should().Be(1);
        reviewed.Status.Should().Be(ProviderStatus.Active);
        reviewed.ContactMethods.Should().NotBeEmpty("somebody else's business is as it was");

        // The team they helped on carries on.
        var helped = await BusinessAsync(world.Helped);
        helped.Members.Select(row => row.UserId.Value).Should().Equal(world.Other.Id);
        helped.Statistics.MemberCount.Should().Be(1);
        helped.Status.Should().Be(ProviderStatus.Active);

        // Theirs is closed, with nothing on it that says how to reach them or where.
        var own = await BusinessAsync(world.Own);
        own.Status.Should().Be(ProviderStatus.Closed);
        own.StatusReason.Should().Be("The only person running it deleted their account.");
        own.HoldsDetailsOf(member).Should().BeFalse();
        own.Location.Should().Be(ProviderLocationContext.None);
        own.ContactMethods.Should().BeEmpty();
        own.Locations.Should().BeEmpty();
        own.ServiceAreas.Should().BeEmpty();
        own.Certifications.Should().BeEmpty();
        own.AvailabilityExceptions.Should().BeEmpty();
        own.Organization.Should().BeNull();
        own.Name.Value.Should().StartWith("Mama Efua");
        own.Members.Should().ContainSingle().Which.Should().Match<ProviderMembership>(row =>
            row.UserId == member && row.Role == ProviderRole.Owner && row.Title == null && !row.IsPubliclyListed);
        own.Verifications.Should().BeEmpty("the one somebody else on the team had asked for goes as well");
        own.VerificationSummary.Should().Be(ProviderVerificationSummary.Unverified);

        (await MediaCountAsync(world.Licence)).Should().Be(0, "the copy of their licence goes with the licence");

        // What another member wrote about it still reads, with the answer it was given.
        var kept = await Factory.ReadAsync(db => db.Set<ProviderReview>().AsNoTracking().SingleAsync(row => row.ProviderId == world.Own));
        kept.ReviewerId.Should().Be(UserId.From(world.Other.Id));
        kept.Body.Should().Be("The best jollof in Peckham.");
        kept.Response.Should().Be("Thank you, come again.");

        var listed = await DataAsync(await world.Other.Client.GetAsync($"{Root}/{world.Own.Value}/reviews"));
        listed.GetRawText().Should().Contain("The best jollof in Peckham.");
    }

    /// <summary>
    /// A page listed as a person is that person: their name, their words, their face. A closed page still opens
    /// from a link, so whatever stayed on it would go on being shown to anybody who has one.
    /// </summary>
    [Fact]
    public async Task A_page_listed_as_a_person_no_longer_says_who_it_was()
    {
        var (member, other) = (await PersonAsync(), await PersonAsync());
        var page = await RegisterAsync(member, "Efua Mensah", type: "Individual");
        var photo = await UploadAsync(member);

        await DataAsync(await member.Client.PostAsJsonAsync($"{Root}/{page.Value}/photos", new { mediaId = photo }, JsonOptions));
        await ReviewAsync(other, page, 5, "She found us a flat in a week.");

        var before = (await DataAsync(await other.Client.GetAsync($"{Root}/{page.Value}"))).GetRawText();
        before.Should().Contain("Efua Mensah").And.Contain("efua-mensah").And.Contain("Home cooking").And.Contain(photo.ToString());

        (await Factory.PreviewModuleAsync(Module, member.Id)).ShouldMatchErasure(await Factory.EraseModuleAsync(Module, member.Id));

        var after = (await DataAsync(await other.Client.GetAsync($"{Root}/{page.Value}"))).GetRawText();
        after.Should().Contain("Closed business");
        after.Should().NotContainEquivalentOf("efua").And.NotContain("Home cooking").And.NotContain(photo.ToString());
        (await BusinessAsync(page)).NamesAPerson.Should().BeFalse();
        (await MediaCountAsync(photo)).Should().Be(0, "their photograph goes with the page that showed it");

        (await DataAsync(await other.Client.GetAsync($"{Root}/{page.Value}/reviews"))).GetRawText()
            .Should().Contain("She found us a flat in a week.", "the review is the other member's");

        (await Factory.EraseModuleAsync(Module, member.Id)).Outcome("your details on businesses only you ran")
            .Should().Be((ErasureOutcome.NothingHeld, 0));
    }

    /// <summary>
    /// A licence keeps whatever identifier it was sent, and nothing checked whose file it names. An erasure
    /// that believed it would delete another member's photograph.
    /// </summary>
    [Fact]
    public async Task A_licence_that_names_somebody_elses_file_does_not_take_it()
    {
        var (member, other) = (await PersonAsync(), await PersonAsync());
        var theirs = await UploadAsync(other);
        var own = await RegisterAsync(member, "Mama Efua's Kitchen");

        await ChangeAsync(own, provider => provider.AddCertification(ProviderCertification.Create(
            ProviderCertificationId.New(), "Food hygiene", "Southwark Council", evidenceMediaId: MediaId.From(theirs)).Value)
            .IsSuccess.Should().BeTrue());

        await Factory.EraseModuleAsync(Module, member.Id);

        (await BusinessAsync(own)).Certifications.Should().BeEmpty();
        (await MediaCountAsync(theirs)).Should().Be(1, "the file is the other member's, whatever the licence said");
    }

    /// <summary>
    /// A closed business opens from a link and a draft does not. Closing one that was never published would
    /// show strangers what only its owner had seen.
    /// </summary>
    [Fact]
    public async Task A_business_that_was_never_published_is_not_shown_to_anybody_by_closing_it()
    {
        var world = await SeedAsync();

        (await world.Other.Client.GetAsync($"{Root}/{world.Draft.Value}")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        await Factory.EraseModuleAsync(Module, world.Member.Id);

        (await BusinessAsync(world.Draft)).Status.Should().Be(ProviderStatus.Archived);
        (await world.Other.Client.GetAsync($"{Root}/{world.Draft.Value}")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        var closed = await DataAsync(await world.Other.Client.GetAsync($"{Root}/{world.Own.Value}"));
        closed.GetProperty("status").GetString().Should().Be("Closed");
        closed.GetProperty("contactMethods").GetArrayLength().Should().Be(0);
        closed.GetRawText().Should().NotContain(Phone).And.NotContain(Address).And.NotContain("TAX-77");
    }

    [Fact]
    public async Task A_second_erasure_reports_only_what_stays_and_a_member_who_held_nothing_reports_nothing()
    {
        var world = await SeedAsync();

        var first = await Factory.EraseModuleAsync(Module, world.Member.Id);
        var again = await Factory.EraseModuleAsync(Module, world.Member.Id);

        again.Where(result => !KeptDataSets.Contains(result.DataSet)).ToList().ShouldHoldNothing();
        again.Where(result => KeptDataSets.Contains(result.DataSet))
            .Should().Equal(first.Where(result => KeptDataSets.Contains(result.DataSet)));

        (await Factory.EraseModuleAsync(Module, (await PersonAsync()).Id)).ShouldHoldNothing();
    }

    /// <summary>
    /// Nothing recounts a rating on a timer. A run that withdrew the reviews and stopped has left the stars
    /// behind, and the next one is the only thing that will ever take them off.
    /// </summary>
    [Fact]
    public async Task A_run_that_stopped_before_the_rating_was_counted_again_is_finished_by_the_next()
    {
        var world = await SeedAsync();
        var member = UserId.From(world.Member.Id);

        await WithContextAsync(async db =>
        {
            foreach (var review in await db.Set<ProviderReview>().Where(row => row.ReviewerId == member).ToListAsync())
            {
                review.Withdraw().IsSuccess.Should().BeTrue();
            }
        });

        (await BusinessAsync(world.Reviewed)).ReviewSummary.TotalReviews.Should().Be(2, "the count is only taken when somebody asks for it");

        await Factory.EraseModuleAsync(Module, world.Member.Id);

        (await BusinessAsync(world.Reviewed)).ReviewSummary.TotalReviews.Should().Be(1);
    }

    [Fact]
    public async Task The_only_owner_of_a_business_with_a_team_must_hand_it_over_before_deleting_their_account()
    {
        var owner = await PersonAsync();
        var manager = await PersonAsync();
        var business = await RegisterAsync(owner, "Kente House");
        await ChangeAsync(business, provider =>
        {
            AddToTeam(provider, owner, manager, ProviderRole.Manager);
            Refuse(provider, UserId.From(owner.Id), DateTimeOffset.UtcNow);
        });

        (await BlockersAsync(owner)).Should().ContainSingle().Which.Should().Match<AccountDeletionBlocker>(blocker =>
            blocker.Module == Module
            && blocker.Kind == AccountDeletionBlockerKind.OwnsProviderWithMembers
            && blocker.SubjectId == business.Value
            && blocker.Description.StartsWith("You are the only owner of Kente House")
            && blocker.Description.EndsWith(", and other people help run it. Make one of them an owner, or close it, first."));
        (await BlockersAsync(manager)).Should().BeEmpty("they may leave whenever they like");

        var shown = await DataAsync(await owner.Client.GetAsync("/api/v1/privacy/deletion/preview"));
        shown.GetProperty("canRequest").GetBoolean().Should().BeFalse();
        shown.GetProperty("blockers").EnumerateArray().Select(blocker => blocker.GetProperty("kind").GetString())
            .Should().Equal(["OwnsProviderWithMembers"], "the app reads the kind by name");

        // Asked all the same, the module takes nothing from the people who still work there.
        var preview = await Factory.PreviewModuleAsync(Module, owner.Id);
        var asked = await Factory.EraseModuleAsync(Module, owner.Id);
        preview.ShouldMatchErasure(asked);
        asked.Outcome("businesses you own that other people help run").Should().Be((ErasureOutcome.Retained, 1));
        asked.Outcome("business teams you belonged to").Should().Be((ErasureOutcome.NothingHeld, 0));
        asked.Outcome("business verifications you asked for").Should().Be((ErasureOutcome.Retained, 1));
        (await BusinessAsync(business)).Should().Match<Provider>(provider =>
            provider.Status == ProviderStatus.Active && provider.ContactMethods.Count == 1 && provider.Members.Count == 2);

        // Somebody else owns it now, so the member can go and the business carries on.
        await ChangeAsync(business, provider =>
            provider.ChangeMemberRole(UserId.From(manager.Id), ProviderRole.Owner, UserId.From(owner.Id)).IsSuccess.Should().BeTrue());

        (await BlockersAsync(owner)).Should().BeEmpty();
        (await Factory.EraseModuleAsync(Module, owner.Id)).Outcome("business teams you belonged to")
            .Should().Be((ErasureOutcome.Deleted, 1));

        var carriedOn = await BusinessAsync(business);
        carriedOn.PrimaryOwnerId.Should().Be(UserId.From(manager.Id));
        carriedOn.Status.Should().Be(ProviderStatus.Active);
        carriedOn.ContactMethods.Should().ContainSingle("how to reach it is the business's own");
        carriedOn.Verifications.Should().ContainSingle().Which.Reason
            .Should().Be("The licence was altered.", "the people who run it still have to put it right");
    }

    [Fact]
    public async Task A_suspended_business_keeps_what_staff_are_looking_at()
    {
        var owner = await PersonAsync();
        var business = await RegisterAsync(owner, "Under review");
        await ChangeAsync(business, provider =>
        {
            Refuse(provider, UserId.From(owner.Id), DateTimeOffset.UtcNow);
            provider.Suspend(DateTimeOffset.UtcNow, "Unlicensed money transmission.").IsSuccess.Should().BeTrue();
        });

        var preview = await Factory.PreviewModuleAsync(Module, owner.Id);
        preview.Result("businesses under review").Should().Match<ErasureResult>(result =>
            result.Outcome == ErasureOutcome.Retained && result.RecordsAffected == 1
            && result.Reason == "Under review. They are closed, and your contact details cleared, when the review ends.");
        preview.Outcome("businesses only you ran").Should().Be((ErasureOutcome.NothingHeld, 0));
        preview.Outcome("business verifications you asked for").Should().Be((ErasureOutcome.Retained, 1));

        preview.ShouldMatchErasure(await Factory.EraseModuleAsync(Module, owner.Id));

        (await BusinessAsync(business)).Should().Match<Provider>(provider =>
            provider.Status == ProviderStatus.Suspended && provider.ContactMethods.Count == 1
            && provider.Verifications.Single().Reason == "The licence was altered.");
    }

    /// <summary>
    /// When staff have decided (23 Dec 2026), how to reach the owner goes either way. One that they let stand is closed
    /// like any other. One that they took down for good stays down: the page of a closed business opens from a link.
    /// </summary>
    [Theory]
    [InlineData(true, ProviderStatus.Closed)]
    [InlineData(false, ProviderStatus.Suspended)]
    public async Task When_staff_have_decided_the_business_is_emptied_and_only_one_they_let_stand_is_closed(
        bool stands, ProviderStatus status)
    {
        var owner = await PersonAsync();
        var business = await RegisterAsync(owner, "Looked at");
        await ChangeAsync(business, provider =>
            provider.Suspend(DateTimeOffset.UtcNow, "Unlicensed money transmission.").IsSuccess.Should().BeTrue());
        (await Factory.EraseModuleAsync(Module, owner.Id)).Outcome("businesses under review")
            .Should().Be((ErasureOutcome.Retained, 1));

        if (stands)
        {
            await ChangeAsync(business, provider =>
                provider.Reinstate(DateTimeOffset.UtcNow, UserId.New(), "The licence is real.").IsSuccess.Should().BeTrue());
        }

        var later = await Factory.EraseModuleAgainAsync(Module, owner.Id);

        later.Outcome("businesses under review").Should().Be((ErasureOutcome.NothingHeld, 0));
        var left = await BusinessAsync(business);
        left.Status.Should().Be(status);
        left.ContactMethods.Should().BeEmpty();
    }

    /// <summary>
    /// An answer about a check can still be on its way when the account goes: Trust names the case, and with the
    /// check gone the case names nothing. The business stays without a badge and without a sentence.
    /// </summary>
    [Fact]
    public async Task A_decision_that_arrives_after_the_erasure_puts_nothing_back()
    {
        var (gone, here) = (await PersonAsync(), await PersonAsync());
        var (closed, open) = (await RegisterAsync(gone, "Kofi Travel"), await RegisterAsync(here, "Ama Travel"));
        var (ofClosed, ofOpen) = (Guid.NewGuid(), Guid.NewGuid());

        await ChangeAsync(closed, provider => Submit(provider, gone, ofClosed));
        await ChangeAsync(open, provider => Submit(provider, here, ofOpen));

        await Factory.EraseModuleAsync(Module, gone.Id);
        await Factory.EraseAccountAsync(gone.Id);

        await Factory.PublishFactsAsync(
            [.. new[] { (Case: ofClosed, Asker: gone), (Case: ofOpen, Asker: here) }.Select(check =>
                new VerificationApprovedIntegrationEvent
                {
                    VerificationId = check.Case,
                    UserId = check.Asker.Id,
                    VerificationType = "Business",
                    Partial = false,
                    ApprovedAt = DateTimeOffset.UtcNow
                })]);
        await Factory.DrainOutboxAsync();

        (await BusinessAsync(open)).VerificationSummary.IsVerified.Should().BeTrue("it was delivered");

        var after = await BusinessAsync(closed);
        after.Verifications.Should().BeEmpty();
        after.VerificationSummary.Should().Be(ProviderVerificationSummary.Unverified);

        static void Submit(Provider provider, Person asker, Guid verification) =>
            provider.SubmitVerification(
                ProviderVerificationKind.Business, ProviderVerificationId.New(), verification, UserId.From(asker.Id),
                DateTimeOffset.UtcNow).IsSuccess.Should().BeTrue();
    }

    /// <summary>
    /// A review of their business can be on its way to them while the account is erased, and a closed business
    /// can still be reviewed afterwards. Neither may start a record about somebody who has gone.
    /// </summary>
    [Fact]
    public async Task Nothing_delivered_after_the_account_is_erased_writes_about_the_member()
    {
        var world = await SeedAsync();
        var late = await PersonAsync();
        await Factory.DrainOutboxAsync();

        await ReviewAsync(late, world.Own, 4, "Good, but slow.");

        await Factory.EraseModuleAsync(Module, world.Member.Id);

        (await Factory.PendingOutboxAsync(limit: 500))
            .Select(message => message.EventType.Split('.')[^1])
            .Where(type => type.StartsWith("Provider", StringComparison.Ordinal))
            .Should().BeEquivalentTo(
                [
                    nameof(ProviderReviewReceivedIntegrationEvent),
                    nameof(ProviderStatusChangedIntegrationEvent), nameof(ProviderStatusChangedIntegrationEvent)
                ],
                "one closed and one archived; nothing announces a withdrawn review or somebody leaving a team");

        await Factory.EraseAccountAsync(world.Member.Id);
        var before = await Factory.FootprintAsync(world.Member.Id);

        await ReviewAsync(await PersonAsync(), world.Own, 5, "Miss it already.");
        await Factory.DrainOutboxAsync();

        (await Factory.FootprintAsync(world.Member.Id)).Should().Be(before);

        var closed = await DataAsync(await world.Other.Client.GetAsync($"{Root}/{world.Own.Value}"));
        closed.GetProperty("owner").GetProperty("displayName").GetString()
            .Should().BeOneOf([null, "Deleted member"], "the page names no owner today, and must not start with this one");
    }

    [Fact]
    public async Task Export_gives_back_what_the_member_wrote_and_told_the_directory()
    {
        var world = await SeedAsync();

        var sections = await Factory.ExportModuleAsync(Module, world.Member.Id);

        var reviews = sections.Records("business reviews you wrote");
        reviews.Should().HaveCount(2, "one they had deleted is still theirs until it is erased");
        reviews.Should().ContainSingle(record => (string?)record["body"] == "Back again, and even better.")
            .Which["rating"].Should().Be(5);

        sections.Records("business recommendations you gave").Should().ContainSingle()
            .Which["note"].Should().Be("They fixed my papers in a week.");
        sections.Records("replies you wrote to business reviews").Should().ContainSingle()
            .Which["reply"].Should().Be("Thank you, come again.");

        var teams = sections.Records("business teams you belonged to");
        teams.Should().HaveCount(3, "their own two, and the one they help on");
        teams.Should().ContainSingle(record => (string?)record["role"] == "Manager").Which["title"].Should().Be("Shop floor");

        var businesses = sections.Records("businesses you own");
        businesses.Should().HaveCount(2);
        var own = businesses.Single(record => (Guid)record["businessId"]! == world.Own.Value);
        own["description"].Should().Be("Home cooking from Accra.");
        ((List<Dictionary<string, object?>>)own["contactMethods"]!).Should().ContainSingle(method => (string?)method["value"] == Phone);
        ((Dictionary<string, object?>)own["location"]!)["address"].Should().Be(Address);
        ((Dictionary<string, object?>)own["registration"]!)["taxIdentifier"].Should().Be("TAX-77");
        ((List<Dictionary<string, object?>>)own["licences"]!).Should().ContainSingle(licence => (string?)licence["reference"] == "FH-1");

        // What a reviewer wrote to them is theirs, and the API gives it to them. The code beside it is for staff.
        sections.Records("business verifications you asked for").Should().ContainSingle()
            .Which.Should().Contain("state", "Rejected").And.Contain("reason", "The licence was altered.");
        ((List<Dictionary<string, object?>>)own["verifications"]!)
            .Select(check => ((string?)check["kind"], (string?)check["state"], (string?)check["reason"]))
            .Should().BeEquivalentTo<(string?, string?, string?)>(
                [("Business", "Rejected", "The licence was altered."), ("Organization", "Verified", null)],
                "an erasure clears the one somebody else on the team had asked for too");

        var values = sections.AllValues();
        values.Should().NotContain(world.Other.Id.ToString());
        values.Should().NotContain(value => value.Contains("The best jollof in Peckham."), "that is somebody else's review");
        values.Should().NotContain(value => value.Contains("DOC_FORGED"));
        sections.AllKeys().Should().NotContain(["reviewerId", "respondedBy", "invitedBy", "submittedBy", "reasonCode", "isFeatured", "members"]);
    }

    // ── What is stored ───────────────────────────────────────────────────────────────────────

    private Task<Provider> BusinessAsync(ProviderId id) =>
        Factory.ReadAsync(db => db.Set<Provider>().IgnoreQueryFilters().AsNoTracking().AsSplitQuery().SingleAsync(row => row.Id == id));

    private async Task<IReadOnlyList<AccountDeletionBlocker>> BlockersAsync(Person person)
    {
        using var scope = Factory.Services.CreateScope();

        return await scope.ServiceProvider.GetServices<IAccountDeletionBlockerProvider>()
            .Single(provider => provider.Module == Module)
            .FindAsync(person.Id);
    }

    // ── Seeding ──────────────────────────────────────────────────────────────────────────────

    private sealed record Person(Guid Id, HttpClient Client);

    private sealed record World(
        Person Member, Person Other, ProviderId Reviewed, ProviderId Helped, ProviderId Own, ProviderId Draft, Guid Licence);

    /// <summary>
    /// A member with something in every data set: through the route that writes it where there is one, and
    /// through the aggregate for what no route writes yet (a team, a recommendation, a reply, a licence, a branch).
    /// </summary>
    private async Task<World> SeedAsync()
    {
        var member = await PersonAsync();
        var other = await PersonAsync();
        var memberId = UserId.From(member.Id);
        var otherId = UserId.From(other.Id);
        var now = DateTimeOffset.UtcNow;

        // Somebody else's business: reviewed twice by the member, who had deleted the first, and once by another.
        var reviewed = await RegisterAsync(await PersonAsync(), "Visa Help Desk");
        await ReviewAsync(member, reviewed, 2, "Not sure about this place.");
        await WithContextAsync(async db =>
            (await db.Set<ProviderReview>().SingleAsync(row => row.ProviderId == reviewed && row.ReviewerId == memberId))
                .MarkDeleted(now, memberId.ToString()));
        await ReviewAsync(member, reviewed, 5, "Back again, and even better.");
        await ReviewAsync(other, reviewed, 3, "It was fine.");

        await WithContextAsync(db =>
        {
            db.Set<ProviderRecommendation>().AddRange(
                ProviderRecommendation.Create(
                    ProviderRecommendationId.New(), reviewed, memberId, RecommendationKind.Testimonial, now,
                    "They fixed my papers in a week.").Value,
                ProviderRecommendation.Create(
                    ProviderRecommendationId.New(), reviewed, otherId, RecommendationKind.Testimonial, now,
                    "Friendly people.").Value);

            return Task.CompletedTask;
        });
        await WithScopeAsync(async services => await services.GetRequiredService<ReviewSummaryService>().RefreshManyAsync(
            [await services.GetRequiredService<DiasporaDbContext>().Set<Provider>().AsSplitQuery().SingleAsync(row => row.Id == reviewed)]));

        // A business the member helps run.
        var helped = await RegisterAsync(other, "Afro Hair Supplies");
        await ChangeAsync(helped, provider =>
            provider.AddMember(ProviderMembershipId.New(), memberId, ProviderRole.Manager, now, otherId, "Shop floor", isPubliclyListed: true)
                .IsSuccess.Should().BeTrue());

        // Their own, open, with every kind of detail on it.
        var own = await RegisterAsync(member, "Mama Efua's Kitchen");
        await ReviewAsync(other, own, 5, "The best jollof in Peckham.");
        await WithContextAsync(async db =>
            (await db.Set<ProviderReview>().SingleAsync(row => row.ProviderId == own))
                .Respond("Thank you, come again.", memberId, now).IsSuccess.Should().BeTrue());
        var licence = await UploadAsync(member);
        await ChangeAsync(own, provider => FillIn(provider, memberId, otherId, licence, now));

        // And one they never published.
        var draft = await RegisterAsync(member, "An idea for a bakery", publish: false);

        return new World(member, other, reviewed, helped, own, draft, licence);
    }

    private static void FillIn(Provider provider, UserId owner, UserId formerHelper, Guid licence, DateTimeOffset now)
    {
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var licenceId = ProviderCertificationId.New();

        provider.UpdateOrganization(
            ProviderOrganizationId.New(), "Efua Mensah trading as Mama Efua", "12345678", "England", null, "TAX-77",
            isNonProfit: false, membershipSize: null, staffSize: 1).IsSuccess.Should().BeTrue();
        provider.AddLocation(ProviderLocation.Create(
            ProviderLocationId.New(), "Market stall", ProviderLocationContext.Create("GB", cityName: "London", addressLine: "Stall 9")))
            .IsSuccess.Should().BeTrue();
        provider.AddServiceArea(ProviderServiceArea.ForRadius(ProviderServiceAreaId.New(), 51.47, -0.07, 5, "GB", "Near home").Value)
            .IsSuccess.Should().BeTrue();
        provider.AddCertification(ProviderCertification.Create(
            licenceId, "Food hygiene", "Southwark Council", reference: "FH-1", evidenceMediaId: MediaId.From(licence)).Value)
            .IsSuccess.Should().BeTrue();
        provider.AddAvailabilityException(
            AvailabilityException.Closure(
                AvailabilityExceptionId.New(), AvailabilityExceptionKind.Holiday, today, today.AddDays(3), "At my sister's wedding").Value,
            today).IsSuccess.Should().BeTrue();
        provider.Members.Single().Describe("Owner and chef", isPubliclyListed: true);

        Refuse(provider, owner, now);
        provider.SubmitVerification(
            ProviderVerificationKind.Organization, ProviderVerificationId.New(), Guid.NewGuid(), formerHelper, now)
            .IsSuccess.Should().BeTrue();
        provider.ApplyVerificationOutcome(ProviderVerificationKind.Organization, ProviderVerificationState.Verified, now)
            .IsSuccess.Should().BeTrue();
    }

    /// <summary>A check they asked for, turned down in the reviewer's own words.</summary>
    private static void Refuse(Provider provider, UserId asker, DateTimeOffset now)
    {
        provider.SubmitVerification(
            ProviderVerificationKind.Business, ProviderVerificationId.New(), Guid.NewGuid(), asker, now).IsSuccess.Should().BeTrue();
        provider.ApplyVerificationOutcome(
            ProviderVerificationKind.Business, ProviderVerificationState.Rejected, now, reasonCode: "DOC_FORGED", reason: "The licence was altered.")
            .IsSuccess.Should().BeTrue();
    }

    private static void AddToTeam(Provider provider, Person owner, Person added, ProviderRole role) =>
        provider.AddMember(ProviderMembershipId.New(), UserId.From(added.Id), role, DateTimeOffset.UtcNow, UserId.From(owner.Id))
            .IsSuccess.Should().BeTrue();

    private async Task<Person> PersonAsync()
    {
        var (_, auth) = await RegisterVerifiedMemberAsync();

        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.Tokens.AccessToken);

        return new Person(auth.User.Id, client);
    }

    private Task<int> MediaCountAsync(Guid id) =>
        Factory.ReadAsync(db => db.Set<MediaAsset>().IgnoreQueryFilters().CountAsync(row => row.Id == MediaId.From(id)));

    private static async Task<ProviderId> RegisterAsync(
        Person owner, string name, bool publish = true, string type = "Business")
    {
        var id = (await DataAsync(await owner.Client.PostAsJsonAsync(Root, new
        {
            name = $"{name} {Guid.NewGuid():N}",
            providerType = type,
            category = "Restaurants",
            description = "Home cooking from Accra.",
            cityName = "London",
            countryCode = "GB",
            addressLine = Address,
            phone = Phone
        }, JsonOptions))).GetProperty("providerId").GetGuid();

        if (publish)
        {
            await DataAsync(await owner.Client.PutAsJsonAsync($"{Root}/{id}/status", new { status = "Active" }, JsonOptions));
        }

        return ProviderId.From(id);
    }

    private static async Task ReviewAsync(Person reviewer, ProviderId business, int rating, string body) =>
        await DataAsync(await reviewer.Client.PostAsJsonAsync($"{Root}/{business.Value}/reviews", new { rating, body }, JsonOptions));

    private static async Task<Guid> UploadAsync(Person person)
    {
        using var form = new MultipartFormDataContent();
        using var file = new ByteArrayContent(OnePixelPng);

        file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(file, "file", "licence.png");
        form.Add(new StringContent("image"), "kind");

        var data = await DataAsync(await person.Client.PostAsync("/api/v1/media/uploads/direct", form));

        return (data.TryGetProperty("mediaId", out var mediaId) ? mediaId : data.GetProperty("id")).GetGuid();
    }

    private Task ChangeAsync(ProviderId id, Action<Provider> change) =>
        WithContextAsync(async db => change(await db.Set<Provider>().AsSplitQuery().SingleAsync(row => row.Id == id)));

    private Task WithContextAsync(Func<DiasporaDbContext, Task> change) =>
        WithScopeAsync(services => change(services.GetRequiredService<DiasporaDbContext>()));

    private async Task WithScopeAsync(Func<IServiceProvider, Task> change)
    {
        using var scope = Factory.Services.CreateScope();

        await change(scope.ServiceProvider);
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
    }

    private static async Task<JsonElement> DataAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.IsSuccessStatusCode.Should().BeTrue($"the request should succeed, got {(int)response.StatusCode}: {body}");

        using var document = JsonDocument.Parse(body);

        return document.RootElement.GetProperty("data").Clone();
    }
}
