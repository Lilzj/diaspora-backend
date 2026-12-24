using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.Contracts.CommunityLife.V1.Events;
using Diaspora.Contracts.Trust.V1.Events;
using Diaspora.Domain.Abstractions;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.CommunityLife.Domain.CommunityEvents;
using Diaspora.Modules.CommunityLife.Domain.Enums;
using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.Modules.CommunityLife.Domain.Memberships;
using Diaspora.Modules.CommunityLife.Domain.Organizations;
using Diaspora.Modules.CommunityLife.Domain.Reports;
using Diaspora.Modules.CommunityLife.Domain.Rsvps;
using Diaspora.Modules.CommunityLife.Domain.Series;
using Diaspora.Modules.CommunityLife.Domain.ValueObjects;
using Diaspora.Modules.Media.Domain.Assets;
using Diaspora.Modules.Notifications.Domain.Notifications;
using Diaspora.Persistence;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// Account erasure and data export reach CommunityLife — 22 Dec 2026, PR 4b.
/// <para>
/// What the member was running on their own ends and everybody coming is told; what they ran for an
/// organisation stays the organisation's; what is over stays without a phone number on it; a draft nobody
/// saw goes. A place they held goes to the next in line. An organisation only they ran is closed, not
/// deleted, with what it still had to come. Reports they filed stay word for word.
/// </para>
/// </summary>
[Collection(CommunityCollection.Name)]
public sealed class CommunityLifePrivacyTests : PooledIdentityTestBase
{
    private const string Module = "CommunityLife";
    private const string Root = "/api/v1/community-life";

    private const string HostName = "The Okafor family";
    private const string Phone = "+44 20 7946 0018";
    private const string ContactName = "Amara";
    private const string OfferMessage = "You know everybody here.";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private static readonly byte[] OnePixelPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    /// <summary>Data sets the erasure keeps unchanged, which report the same on every run.</summary>
    private static readonly string[] KeptDataSets =
    [
        "events you organised",
        "events you organised for an organisation",
        "events under review",
        "repeating events you organised",
        "repeating events you organised for an organisation",
        "organisations you created",
        "organisations you own that have other members",
        "organisations under review",
        "reports you filed",
        "moderation notes you wrote",
    ];

    public CommunityLifePrivacyTests(CustomWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task Erasure_ends_what_the_member_ran_alone_and_takes_back_what_they_did_elsewhere()
    {
        var world = await SeedAsync();
        var member = world.Member;

        var historyRows = await Factory.OwnedRowsAsync<RsvpHistoryEntry>();
        var membershipRows = await Factory.OwnedRowsAsync<MembershipHistoryEntry>();
        var bodyBefore = await OrganisationAsync(world.Body);
        var invitedBefore = await OrganisationAsync(world.InvitedBy);
        var pastBefore = await EventAsync(world.OrganisersPast);
        var attendeeBefore = await HeldAboutAsync(world.Attendee.Id);

        var preview = await Factory.PreviewModuleAsync(Module, member.Id);

        preview.Outcome("events you organised").Should().Be((ErasureOutcome.Retained, 5),
            "one to come, one that is over, and the three dates of their series");
        preview.Outcome("events you organised for an organisation").Should().Be((ErasureOutcome.Retained, 1));
        preview.Outcome("events under review").Should().Be((ErasureOutcome.NothingHeld, 0));
        preview.Outcome("event drafts").Should().Be((ErasureOutcome.Deleted, 5),
            "a draft, an event they deleted, and a series never announced with its two dates");
        preview.Outcome("repeating events you organised").Should().Be((ErasureOutcome.Retained, 1));
        preview.Outcome("contact details, host names and addresses on your events").Should().Be((ErasureOutcome.Anonymized, 6),
            "the five events that stay and the series that stamped three of them");
        preview.Outcome("event responses").Should().Be((ErasureOutcome.Deleted, 2));
        preview.Outcome("organisation memberships").Should().Be((ErasureOutcome.Deleted, 2), "one current and one invitation");
        preview.Outcome("offers to hand over an organisation").Should().Be((ErasureOutcome.Deleted, 1));
        preview.Outcome("organisations you created").Should().Be((ErasureOutcome.NothingHeld, 0));
        preview.Outcome("your entries as a speaker or leader").Should().Be((ErasureOutcome.Deleted, 2));
        preview.Outcome("reports you filed").Should().Be((ErasureOutcome.Retained, 1));
        preview.Outcome("moderation notes you wrote").Should().Be((ErasureOutcome.Retained, 1));

        preview.Should().OnlyContain(result => result.Outcome != ErasureOutcome.Retained
            || !string.IsNullOrWhiteSpace(result.Reason), "a retained set always says why");

        var erased = await Factory.EraseModuleAsync(Module, member.Id);
        preview.ShouldMatchErasure(erased);

        // Theirs to come: called off, everybody's place given back, and nothing left that says how to reach them.
        var upcoming = await EventAsync(world.Upcoming);
        upcoming.Status.Should().Be(EventStatus.Cancelled);
        upcoming.CancellationReason.Should().Be("The organiser deleted their account.");
        upcoming.Capacity.GoingCount.Should().Be(0);
        upcoming.OrganizerUserId.Should().Be(UserId.From(member.Id), "it shows them as a deleted member");
        NamesNobody(upcoming);

        (await ResponseAsync(world.Upcoming, world.Attendee.Id))!.Should().Match<EventRsvp>(response =>
            response.Status == RsvpStatus.Cancelled && response.DeclineReason == RsvpDeclineReason.EventCancelled,
            "released by the cancellation, which counts against nobody");
        (await MediaExistsAsync(world.Photo)).Should().BeTrue("a cancelled event keeps its pictures");

        // Theirs and over: the record of it stays, for the people who were there.
        var past = await EventAsync(world.Past);
        past.Status.Should().Be(EventStatus.Completed);
        past.Capacity.GoingCount.Should().Be(2);
        NamesNobody(past);

        // Their series and every date of it.
        var series = await Factory.ReadAsync(db => db.Set<EventSeries>().AsNoTracking().SingleAsync(row => row.Id == world.Series));
        series.Status.Should().Be(EventSeriesStatus.Cancelled);
        series.CancelledOccurrenceCount.Should().Be(3);
        series.Contact.Should().Be(ContactDetails.Empty);
        series.HostName.Should().BeNull();
        series.Venue.SaysWhere.Should().BeFalse();

        var dates = await DatesAsync(world.Series);
        dates.Should().HaveCount(3).And.OnlyContain(date => date.Status == EventStatus.Cancelled);
        dates.ForEach(NamesNobody);
        (await ResponseAsync(world.FirstDate, world.Attendee.Id))!.DeclineReason.Should().Be(RsvpDeclineReason.EventCancelled);

        // What nobody else ever saw, or nobody answered: gone, with its file.
        (await Factory.ReadAsync(db => db.Set<CommunityEvent>().IgnoreQueryFilters()
                .CountAsync(row => row.Id == world.Draft || row.Id == world.Deleted || row.SeriesId == world.DraftSeries)))
            .Should().Be(0);
        (await Factory.ReadAsync(db => db.Set<EventSeries>().IgnoreQueryFilters().CountAsync(row => row.Id == world.DraftSeries)))
            .Should().Be(0);
        (await MediaExistsAsync(world.DraftPhoto)).Should().BeFalse("a purged draft takes its file and the file's row with it");

        // Somebody else's full event: their place went to the next in line, and nothing says they had it.
        var others = await EventAsync(world.OrganisersEvent);
        others.Status.Should().Be(EventStatus.Published);
        others.Capacity.GoingCount.Should().Be(1, "the member's party of two left and the one waiting came in");
        others.Capacity.WaitlistCount.Should().Be(0);
        (await ResponseAsync(world.OrganisersEvent, world.Attendee.Id))!.Status.Should().Be(RsvpStatus.Going);

        others.Speakers.Should().ContainSingle().Which.Name.Should().Be("Kofi Mensah");
        others.AgendaItems.Select(item => (item.Title, item.SpeakerName)).Should().Equal(
            [("Welcome", (string?)null), ("Questions", "Kofi Mensah")], "their session stays on the programme, without their name");

        // What the organiser counted at a door that has closed does not change.
        var pastAfter = await EventAsync(world.OrganisersPast);
        pastAfter.Capacity.Should().Be(pastBefore.Capacity);

        (await Factory.ReadAsync(db => db.Set<EventRsvp>().CountAsync(row => row.AttendeeUserId == UserId.From(member.Id))))
            .Should().Be(0);
        (await Factory.ReadAsync(db => db.Set<OrganizationMembership>().CountAsync(row => row.MemberUserId == UserId.From(member.Id))))
            .Should().Be(0);
        (await Factory.OwnedRowsAsync<MembershipHistoryEntry>()).Should().Be(membershipRows - 3,
            "two steps of the one that began with an invitation, and one of the other: their history goes with them");
        historyRows.Should().BeGreaterThan(0);
        (await OffersAsync(world.Body)).Should().Be(0, "they were asked to take it over, and cannot answer any more");

        // The organisations: one member and one organiser fewer, and one invitation fewer to answer.
        var body = await OrganisationAsync(world.Body);
        body.Statistics.MemberCount.Should().Be(bodyBefore.Statistics.MemberCount - 1);
        body.Statistics.VolunteerCount.Should().Be(bodyBefore.Statistics.VolunteerCount - 1);
        body.Leaders.Should().ContainSingle().Which.Name.Should().Be("Ngozi Bello");
        body.Status.Should().Be(bodyBefore.Status);

        invitedBefore.Statistics.PendingRequestCount.Should().Be(1);
        (await OrganisationAsync(world.InvitedBy)).Statistics.PendingRequestCount.Should().Be(0);

        // Their report and their note, word for word.
        (await Factory.ReadAsync(db => db.Set<CommunityLifeReport>().AsNoTracking()
                .SingleAsync(report => report.ReportedByUserId == UserId.From(member.Id))))
            .Detail.Should().Be("Nobody answers the phone.");
        (await EventAsync(world.OrganisersEvent)).ModerationNotes.Should().ContainSingle()
            .Which.AuthorId.Should().Be(UserId.From(member.Id));

        // Nobody else lost anything.
        (await HeldAboutAsync(world.Attendee.Id)).Should().Be(attendeeBefore);

        (await Factory.PreviewAccountErasureAsync(member.Id)).ModulesWithoutErasureProvider.Should().NotContain(Module);
    }

    /// <summary>
    /// An organisation's event is the organisation's (Q9): it goes on, with the contact details the people
    /// coming use, and shows its organiser as a deleted member.
    /// </summary>
    [Fact]
    public async Task An_organisations_event_survives_its_organiser()
    {
        var organiser = await PersonAsync();
        var member = await PersonAsync();
        var attendee = await PersonAsync();

        var body = await OrganisationAsync(organiser);
        await JoinAsync(body, organiser, member, "Organizer");

        var theirs = await PublishedEventAsync(member, organisation: body);
        await RespondAsync(attendee, theirs, "Going", partySize: 2);
        await Factory.DrainOutboxAsync();

        var preview = await Factory.PreviewModuleAsync(Module, member.Id);
        var erased = await Factory.EraseModuleAsync(Module, member.Id);
        preview.ShouldMatchErasure(erased);

        erased.Result("events you organised for an organisation").Should().Match<ErasureResult>(result =>
            result.Outcome == ErasureOutcome.Retained && result.RecordsAffected == 1 && result.Reason != null);
        erased.Outcome("events you organised").Should().Be((ErasureOutcome.NothingHeld, 0));
        erased.Outcome("contact details, host names and addresses on your events").Should().Be((ErasureOutcome.NothingHeld, 0));

        var stored = await EventAsync(theirs);
        stored.Status.Should().Be(EventStatus.Published);
        stored.Contact.Phone.Should().Be(Phone, "it is how the people coming reach the organisation");
        stored.HostName.Should().Be(HostName);
        stored.OrganizerUserId.Should().Be(UserId.From(member.Id));
        stored.Capacity.GoingCount.Should().Be(2);
        (await ResponseAsync(theirs, attendee.Id))!.Status.Should().Be(RsvpStatus.Going);

        // The organisation can still call it off itself.
        var cancelled = await organiser.Client.PostAsJsonAsync($"{Root}/events/{theirs.Value}/cancel", new { reason = "Rained off." }, JsonOptions);
        cancelled.IsSuccessStatusCode.Should().BeTrue(await cancelled.Content.ReadAsStringAsync());
    }

    /// <summary>
    /// Closed, not deleted (Q10), and whatever it still had to come goes with it, whoever was organising it:
    /// there is nobody left to run it. Its name stays, for the people who used to belong.
    /// </summary>
    [Fact]
    public async Task An_organisation_only_they_ran_is_closed_with_what_it_had_to_come()
    {
        var member = await PersonAsync();
        var former = await PersonAsync();
        var attendee = await PersonAsync();

        var body = await OrganisationAsync(member, contact: true);
        var membership = await JoinAsync(body, member, former, "Organizer");

        var theirs = await PublishedEventAsync(member, organisation: body);
        var formers = await PublishedEventAsync(former, organisation: body);
        await RespondAsync(attendee, theirs, "Going");
        await RespondAsync(attendee, formers, "Going");

        // The other organiser is no longer in the organisation; the event they announced for it still is.
        var removed = await member.Client.DeleteAsync($"{Root}/organizations/{body.Value}/members/{membership}");
        removed.IsSuccessStatusCode.Should().BeTrue(await removed.Content.ReadAsStringAsync());
        await LeaderAsync(member, body, member.Id);
        await Factory.DrainOutboxAsync();

        var preview = await Factory.PreviewModuleAsync(Module, member.Id);
        preview.Outcome("contact details of organisations only you ran").Should().Be((ErasureOutcome.Anonymized, 1));
        preview.Outcome("organisations you created").Should().Be((ErasureOutcome.Retained, 1));
        preview.Outcome("organisation memberships").Should().Be((ErasureOutcome.Deleted, 1));

        preview.ShouldMatchErasure(await Factory.EraseModuleAsync(Module, member.Id));

        var closed = await OrganisationAsync(body);
        closed.Status.Should().Be(OrganizationStatus.Archived);
        closed.IsDeleted.Should().BeFalse("closed, never purged");
        closed.Name.Value.Should().StartWith("Privacy Association");
        closed.Contact.Should().Be(ContactDetails.Empty);
        closed.SocialLinks.Should().Be(SocialLinks.None);
        closed.Latitude.Should().BeNull();
        closed.Longitude.Should().BeNull();
        closed.Leaders.Should().BeEmpty();
        closed.Statistics.MemberCount.Should().Be(0);
        closed.Statistics.AdministratorCount.Should().Be(0);

        foreach (var id in new[] { theirs, formers })
        {
            (await EventAsync(id)).Status.Should().Be(EventStatus.Cancelled);
            (await ResponseAsync(id, attendee.Id))!.DeclineReason.Should().Be(RsvpDeclineReason.EventCancelled);
        }

        NamesNobody(await EventAsync(theirs));
        (await EventAsync(formers)).Contact.Phone.Should().Be(Phone, "another member typed it, and nobody asked to erase them");

        // Asked again, it has nothing left to close and says the same about what stays.
        var again = await Factory.EraseModuleAsync(Module, member.Id);
        again.Outcome("events you organised for an organisation").Should().Be((ErasureOutcome.Retained, 1));
        again.Outcome("organisations you created").Should().Be((ErasureOutcome.Retained, 1));
        again.Where(result => !KeptDataSets.Contains(result.DataSet)).ToList().ShouldHoldNothing();
    }

    /// <summary>
    /// What a reviewer wrote was for whoever ran the organisation, and is often about them. It goes with the contact
    /// details, and an answer from Trust that arrives afterwards finds nothing to put a mark back on.
    /// </summary>
    [Fact]
    public async Task What_a_reviewer_wrote_about_a_closed_organisation_goes_and_a_late_answer_changes_nothing()
    {
        var member = await PersonAsync();
        var body = await OrganisationAsync(member);
        var verification = Guid.NewGuid();

        await WithContextAsync(async db =>
        {
            var organization = await db.Set<Organization>().SingleAsync(row => row.Id == body);
            var asked = DateTimeOffset.UtcNow.AddHours(-2);
            organization.SubmitForVerification(verification, UserId.From(member.Id), asked).IsSuccess.Should().BeTrue();
            organization.ApplyVerificationOutcome(
                OrganizationVerificationState.Rejected, verification, badge: null, "The certificate has been altered.",
                asked.AddHours(1));
        });
        await Factory.DrainOutboxAsync();
        (await OrganisationAsync(body)).TrustMark.Reason.Should().NotBeNull();
        (await Factory.ExportModuleAsync(Module, member.Id)).AllValues()
            .Should().Contain("The certificate has been altered.", "whoever it is about can take along what goes");

        var preview = await Factory.PreviewModuleAsync(Module, member.Id);
        preview.Outcome("contact details of organisations only you ran").Should().Be((ErasureOutcome.Anonymized, 1));
        preview.ShouldMatchErasure(await Factory.EraseModuleAsync(Module, member.Id));

        (await OrganisationAsync(body)).TrustMark.Should().Be(CommunityLifeTrustMark.Unverified);

        await Factory.PublishFactsAsync(new VerificationApprovedIntegrationEvent
        {
            VerificationId = verification,
            UserId = member.Id,
            VerificationType = "Organization",
            Partial = false,
            ApprovedAt = DateTimeOffset.UtcNow
        });
        await Factory.DrainOutboxAsync();

        (await OrganisationAsync(body)).TrustMark.Should().Be(CommunityLifeTrustMark.Unverified);
    }

    /// <summary>
    /// The account's deletion is refused while the member alone owns an organisation others belong to, so
    /// this is only what the provider answers if it is asked all the same: it leaves the organisation as it
    /// is, owner included, and says why. A second owner carries one on, and lets the first go.
    /// </summary>
    [Fact]
    public async Task An_organisation_with_other_members_keeps_its_only_owner_and_one_with_a_second_owner_carries_on()
    {
        var member = await PersonAsync();
        var other = await PersonAsync();

        var alone = await OrganisationAsync(member, contact: true);
        await OfferAsync(alone, member, await JoinAsync(alone, member, other, "Member"));

        var shared = await OrganisationAsync(member, contact: true);
        await JoinAsync(shared, member, other, "Owner");
        await Factory.DrainOutboxAsync();

        var preview = await Factory.PreviewModuleAsync(Module, member.Id);
        var erased = await Factory.EraseModuleAsync(Module, member.Id);
        preview.ShouldMatchErasure(erased);

        erased.Outcome("organisations you own that have other members").Should().Be((ErasureOutcome.Retained, 1));
        erased.Outcome("organisation memberships").Should().Be((ErasureOutcome.Deleted, 1));
        erased.Outcome("offers to hand over an organisation").Should().Be((ErasureOutcome.Deleted, 1));
        erased.Outcome("contact details of organisations only you ran").Should().Be((ErasureOutcome.NothingHeld, 0));
        (await OffersAsync(alone)).Should().Be(0, "nobody is left who can hand it over");

        var kept = await OrganisationAsync(alone);
        kept.Status.Should().NotBe(OrganizationStatus.Archived);
        kept.Contact.Phone.Should().Be(Phone);
        (await OwnersAsync(alone)).Should().Equal(member.Id);

        var carriedOn = await OrganisationAsync(shared);
        carriedOn.Status.Should().NotBe(OrganizationStatus.Archived);
        carriedOn.Contact.Phone.Should().Be(Phone, "it is the organisation's, and somebody is still running it");
        carriedOn.Statistics.MemberCount.Should().Be(1);
        carriedOn.Statistics.AdministratorCount.Should().Be(1);
        (await OwnersAsync(shared)).Should().Equal(other.Id);
    }

    /// <summary>
    /// What a moderator is holding may be the evidence (Q13): the people coming are still told that a hidden
    /// event is off, a removed organisation is still closed, and the contact details on both stay until the
    /// review ends.
    /// </summary>
    [Fact]
    public async Task What_a_moderator_is_holding_is_ended_and_keeps_its_details()
    {
        var member = await PersonAsync();
        var attendee = await PersonAsync();

        var held = await PublishedEventAsync(member);
        await RespondAsync(attendee, held, "Going");
        var body = await OrganisationAsync(member, contact: true);

        var moderator = UserId.New();
        await WithContextAsync(async db =>
        {
            (await db.Set<CommunityEvent>().SingleAsync(row => row.Id == held)).Hide("Is this real?", moderator, DateTimeOffset.UtcNow);
            (await db.Set<Organization>().SingleAsync(row => row.Id == body)).Suspend("Takes money for visas.", moderator, DateTimeOffset.UtcNow);
        });
        (await OrganisationAsync(body)).Status.Should().Be(OrganizationStatus.Suspended);
        await Factory.DrainOutboxAsync();

        var preview = await Factory.PreviewModuleAsync(Module, member.Id);
        preview.Result("events under review").Should().Match<ErasureResult>(result =>
            result.Outcome == ErasureOutcome.Retained && result.RecordsAffected == 1
            && result.Reason == "Under review. Your contact details on them are deleted when the review ends.");
        preview.Outcome("organisations under review").Should().Be((ErasureOutcome.Retained, 1));

        var first = await Factory.EraseModuleAsync(Module, member.Id);
        preview.ShouldMatchErasure(first);

        var stored = await EventAsync(held);
        stored.Status.Should().Be(EventStatus.Cancelled);
        stored.ModerationState.Should().Be(CommunityLifeModerationState.Hidden);
        stored.Contact.Phone.Should().Be(Phone);
        (await ResponseAsync(held, attendee.Id))!.DeclineReason.Should().Be(RsvpDeclineReason.EventCancelled);

        var organisation = await OrganisationAsync(body);
        organisation.Status.Should().Be(OrganizationStatus.Archived, "lifting the suspension must not reopen it with nobody to run it");
        organisation.ModerationState.Should().Be(CommunityLifeModerationState.Suspended);
        organisation.Contact.Phone.Should().Be(Phone);
        (await OwnersAsync(body)).Should().Equal([member.Id], "who ran it is part of what is being reviewed");

        var again = await Factory.EraseModuleAsync(Module, member.Id);
        again.Outcome("events under review").Should().Be((ErasureOutcome.Retained, 1));
        again.Outcome("organisations under review").Should().Be((ErasureOutcome.Retained, 1));
        again.Where(result => !KeptDataSets.Contains(result.DataSet)).ToList().ShouldHoldNothing();
    }

    /// <summary>
    /// When nobody has to look any more (23 Dec 2026), what was held is one of theirs like any other. Their own
    /// membership of the organisation went with the first run, and an event for it must not keep their phone number
    /// because of that. One that nobody ever answered has nobody left for whom it would stay, and takes along what was
    /// reported about it: no later run could find that, and Trust has the same with its case.
    /// </summary>
    [Fact]
    public async Task What_a_moderator_was_holding_is_emptied_afterwards_and_goes_when_nobody_ever_answered_it()
    {
        var member = await PersonAsync();
        var attendee = await PersonAsync();
        var body = await OrganisationAsync(member, contact: true);
        var (own, forTheBody, unanswered) = (
            await PublishedEventAsync(member), await PublishedEventAsync(member, body), await PublishedEventAsync(member));
        await RespondAsync(attendee, own, "Going");
        await RespondAsync(attendee, forTheBody, "Going");
        await ReportAsync(attendee, own, "They want money for a visa.");
        await ReportAsync(attendee, unanswered, "This one too.");
        await WithContextAsync(async db =>
        {
            foreach (var id in new[] { own, forTheBody, unanswered })
            {
                (await db.Set<CommunityEvent>().SingleAsync(row => row.Id == id))
                    .Suspend("Takes money for visas.", UserId.New(), DateTimeOffset.UtcNow);
            }
        });
        await Factory.DrainOutboxAsync();

        (await Factory.EraseModuleAsync(Module, member.Id)).Outcome("events under review")
            .Should().Be((ErasureOutcome.Retained, 3));
        (await EventAsync(forTheBody)).Contact.Phone.Should().Be(Phone);
        (await ReportedAsync(own, unanswered)).Should().BeEquivalentTo([own.Value, unanswered.Value]);

        var later = await Factory.EraseModuleAgainAsync(Module, member.Id);

        later.Outcome("events under review").Should().Be((ErasureOutcome.NothingHeld, 0));

        foreach (var id in new[] { own, forTheBody })
        {
            var stored = await EventAsync(id);
            stored.Contact.Phone.Should().BeNull();
            stored.ModerationState.Should().Be(CommunityLifeModerationState.Suspended, "it is not put back for that");
            (await ResponseAsync(id, attendee.Id)).Should().NotBeNull("it is part of what somebody else did");
        }

        (await Factory.ReadAsync(db => db.Set<CommunityEvent>().IgnoreQueryFilters().AnyAsync(row => row.Id == unanswered)))
            .Should().BeFalse();
        (await ReportedAsync(own, unanswered)).Should().Equal([own.Value], "a complaint may still need that one");
    }

    [Fact]
    public async Task Two_erased_members_who_reported_the_same_event_both_keep_their_report()
    {
        var organiser = await PersonAsync();
        var first = await PersonAsync();
        var second = await PersonAsync();

        var reported = await PublishedEventAsync(organiser);
        await ReportAsync(first, reported, "Not at that address.");
        await ReportAsync(second, reported, "The hall says it is closed that day.");

        foreach (var person in new[] { first, second })
        {
            (await Factory.EraseModuleAsync(Module, person.Id)).Outcome("reports you filed").Should().Be((ErasureOutcome.Retained, 1));
            await Factory.EraseAccountAsync(person.Id);
        }

        (await Factory.ReadAsync(db => db.Set<CommunityLifeReport>().AsNoTracking()
                .Where(report => report.SubjectId == reported.Value)
                .Select(report => new { Reporter = report.ReportedByUserId, report.Detail })
                .ToListAsync()))
            .Should().BeEquivalentTo(new[]
            {
                new { Reporter = UserId.From(first.Id), Detail = "Not at that address." },
                new { Reporter = UserId.From(second.Id), Detail = "The hall says it is closed that day." }
            });
    }

    [Fact]
    public async Task A_second_erasure_reports_only_what_stays_and_a_member_who_held_nothing_reports_nothing()
    {
        var world = await SeedAsync();

        var first = await Factory.EraseModuleAsync(Module, world.Member.Id);
        var again = await Factory.EraseModuleAsync(Module, world.Member.Id);

        again.Where(result => !KeptDataSets.Contains(result.DataSet)).ToList().ShouldHoldNothing();

        again.Where(result => KeptDataSets.Contains(result.DataSet))
            .Select(result => (result.DataSet, result.Outcome, result.RecordsAffected))
            .Should().Equal(first.Where(result => KeptDataSets.Contains(result.DataSet))
                .Select(result => (result.DataSet, result.Outcome, result.RecordsAffected)),
                "what stays is still held, and reported the same on every run");

        (await Factory.EraseModuleAsync(Module, (await PersonAsync()).Id)).ShouldHoldNothing();
    }

    /// <summary>
    /// The cancellation, the withdrawal and the departure go out through the outbox. The people coming are
    /// told that the event is off; the one who was waiting, that they are in; and nothing that answers any of
    /// it writes about the member, erased by then.
    /// </summary>
    [Fact]
    public async Task Everybody_coming_is_told_and_nothing_delivered_afterwards_names_the_member()
    {
        var world = await SeedAsync();
        var member = world.Member;

        await Factory.EraseModuleAsync(Module, member.Id);

        var pending = (await Factory.PendingOutboxAsync(limit: 500))
            .Select(message => message.EventType.Split('.')[^1])
            .ToHashSet();

        pending.Should().Contain(
        [
            nameof(EventCancelledIntegrationEvent),
            nameof(EventArchivedIntegrationEvent),
            nameof(RsvpWithdrawnIntegrationEvent),
            nameof(RsvpSubmittedIntegrationEvent),
            nameof(OrganizationMemberLeftIntegrationEvent)
        ]);
        pending.Should().NotContain(nameof(EventUpdatedIntegrationEvent), "nobody is told that a phone number went");

        await Factory.EraseAccountAsync(member.Id);
        var before = await Factory.FootprintAsync(member.Id);

        await Factory.DrainOutboxAsync();

        foreach (var cancelled in new[] { world.Upcoming, world.FirstDate })
        {
            (await CancellationsToldAsync(world.Attendee.Id, cancelled)).Should().Be(1);
            (await CancellationsToldAsync(member.Id, cancelled)).Should().Be(0);
        }

        (await CancellationsToldAsync(world.Attendee.Id, world.ForTheBody)).Should().Be(0, "that one is still on");

        (await Factory.ReadAsync(db => db.Set<Notification>().AsNoTracking()
                .CountAsync(message => message.RecipientUserId == UserId.From(world.Attendee.Id)
                                       && message.TemplateKey != "events.cancelled"
                                       && message.Source.SubjectId == world.OrganisersEvent.Value.ToString())))
            .Should().BeGreaterThan(0, "the one waiting is told that they are in");

        (await Factory.FootprintAsync(member.Id)).Should().Be(before);
    }

    [Fact]
    public async Task Export_gives_back_what_the_member_ran_and_did_and_withholds_the_safety_records()
    {
        var world = await SeedAsync();
        await OrganisationAsync(world.Member, contact: true);

        var sections = await Factory.ExportModuleAsync(Module, world.Member.Id);

        var events = sections.Records("events you organised");
        events.Should().HaveCount(10, "every event they organised, dates of a series, drafts and the deleted one included");
        events.Should().ContainSingle(record => record["deletedAt"] != null);

        var upcoming = events.Single(record => (Guid?)record["eventId"] == world.Upcoming.Value);
        upcoming["hostName"].Should().Be(HostName);
        upcoming["status"].Should().Be("Published");
        upcoming["going"].Should().Be(2);
        ((IReadOnlyDictionary<string, object?>)upcoming["contact"]!)["phone"].Should().Be(Phone);
        ((IReadOnlyDictionary<string, object?>)upcoming["venue"]!)["addressLine1"].Should().Be("1 High Street");

        sections.Records("repeating events you organised").Should().HaveCount(2);

        var responses = sections.Records("event responses");
        responses.Should().HaveCount(2);
        var response = responses.Single(record => (Guid?)record["eventId"] == world.OrganisersEvent.Value);
        response["partySize"].Should().Be(2);
        response["note"].Should().Be("We may be late.");
        ((IEnumerable<Dictionary<string, object?>>)response["history"]!).Should().NotBeEmpty();

        var memberships = sections.Records("organisation memberships");
        memberships.Select(record => (record["role"], record["status"])).Should().BeEquivalentTo(
            new (object?, object?)[] { ("Organizer", "Active"), ("Member", "Invited"), ("Owner", "Active") });

        var offer = sections.Records("offers to hand over an organisation").Should().ContainSingle().Subject;
        offer["youOffered"].Should().Be(false);
        offer["message"].Should().Be(OfferMessage);
        offer["organisation"].Should().Be((await OrganisationAsync(world.Body)).Name.Value);

        sections.Records("organisations you created").Should().ContainSingle()
            .Which["mission"].Should().Be("To look after each other.");

        sections.Records("your entries as a speaker or leader").Select(record => (record["as"], record["name"])).Should()
            .BeEquivalentTo(new (object?, object?)[] { ("speaker", "Amara Okafor"), ("leader", "Amara Okafor") });

        sections.Records("reports you filed").Should().ContainSingle()
            .Which["detail"].Should().Be("Nobody answers the phone.");

        foreach (var withheld in new[]
                 {
                     "moderation notes on your events and organisations",
                     "report counts and moderation state of your events and organisations",
                     "moderators' notes on the reports you filed",
                     "pages of organisations you created and no longer run"
                 })
        {
            var section = sections.Should().ContainSingle(candidate => candidate.DataSet == withheld).Subject;
            section.Records.Should().BeEmpty();
            section.WithheldReason.Should().NotBeNullOrWhiteSpace();
        }

        // Nobody else in it, and nothing the safety team holds.
        var values = sections.AllValues();
        values.Should().NotContain(world.Organiser.Id.ToString());
        values.Should().NotContain(world.Attendee.Id.ToString());
        values.Should().NotContain("Staff only.");
        sections.AllKeys().Should().NotContain(
            ["checkedInBy", "decidedBy", "invitedBy", "changedBy", "moderationState", "reportCount", "resolutionNote", "resolvedBy"]);

        (await Factory.ExportAccountAsync(world.Member.Id)).ModulesWithoutExportProvider.Should().NotContain(Module);
    }

    // ── What is stored ───────────────────────────────────────────────────────────────────────

    private static void NamesNobody(CommunityEvent communityEvent)
    {
        communityEvent.Contact.Should().Be(ContactDetails.Empty, "the contact's name counts as much as the phone number");
        communityEvent.HostName.Should().BeNull();
        communityEvent.Venue.SaysWhere.Should().BeFalse("the address may be the member's home");
    }

    private Task<CommunityEvent> EventAsync(CommunityEventId id) =>
        Factory.ReadAsync(db => db.Set<CommunityEvent>().IgnoreQueryFilters().AsNoTracking().SingleAsync(row => row.Id == id));

    private Task<List<CommunityEvent>> DatesAsync(EventSeriesId id) =>
        Factory.ReadAsync(db => db.Set<CommunityEvent>().IgnoreQueryFilters().AsNoTracking()
            .Where(row => row.SeriesId == id).OrderBy(row => row.SeriesSequence).ToListAsync());

    private Task<Organization> OrganisationAsync(OrganizationId id) =>
        Factory.ReadAsync(db => db.Set<Organization>().IgnoreQueryFilters().AsNoTracking().SingleAsync(row => row.Id == id));

    private Task<EventRsvp?> ResponseAsync(CommunityEventId eventId, Guid attendee) =>
        Factory.ReadAsync(db => db.Set<EventRsvp>().AsNoTracking()
            .SingleOrDefaultAsync(row => row.EventId == eventId && row.AttendeeUserId == UserId.From(attendee)));

    private Task<List<Guid>> OwnersAsync(OrganizationId id) =>
        Factory.ReadAsync(async db => (await db.Set<OrganizationMembership>().AsNoTracking()
                .Where(row => row.OrganizationId == id && row.Role == MembershipRole.Owner && row.Status == MembershipStatus.Active)
                .ToListAsync())
            .ConvertAll(row => row.MemberUserId.Value));

    private Task<int> OffersAsync(OrganizationId id) =>
        Factory.ReadAsync(db => db.Set<OrganizationOwnershipOffer>().CountAsync(row => row.OrganizationId == id));

    private Task<bool> MediaExistsAsync(Guid id) =>
        Factory.ReadAsync(db => db.Set<MediaAsset>().IgnoreQueryFilters().AnyAsync(row => row.Id == MediaId.From(id)));

    private Task<int> CancellationsToldAsync(Guid recipient, CommunityEventId eventId) =>
        Factory.ReadAsync(db => db.Set<Notification>().IgnoreQueryFilters().AsNoTracking()
            .CountAsync(message => message.RecipientUserId == UserId.From(recipient)
                                   && message.TemplateKey == "events.cancelled"
                                   && message.Source.SubjectId == eventId.Value.ToString()));

    /// <summary>How many rows of each kind the module holds in one member's name.</summary>
    private sealed record Held(int Responses, int Memberships, int Reports, int Events);

    private Task<Held> HeldAboutAsync(Guid person) =>
        Factory.ReadAsync(async db =>
        {
            var id = UserId.From(person);

            return new Held(
                await db.Set<EventRsvp>().CountAsync(row => row.AttendeeUserId == id),
                await db.Set<OrganizationMembership>().CountAsync(row => row.MemberUserId == id),
                await db.Set<CommunityLifeReport>().CountAsync(row => row.ReportedByUserId == id),
                await db.Set<CommunityEvent>().IgnoreQueryFilters().CountAsync(row => row.OrganizerUserId == id));
        });

    // ── Seeding ──────────────────────────────────────────────────────────────────────────────

    private sealed record Person(Guid Id, HttpClient Client);

    private sealed record World(
        Person Member,
        Person Attendee,
        Person Organiser,
        CommunityEventId Upcoming,
        CommunityEventId Past,
        CommunityEventId Draft,
        CommunityEventId Deleted,
        EventSeriesId Series,
        CommunityEventId FirstDate,
        EventSeriesId DraftSeries,
        CommunityEventId OrganisersEvent,
        CommunityEventId OrganisersPast,
        OrganizationId Body,
        CommunityEventId ForTheBody,
        OrganizationId InvitedBy,
        Guid Photo,
        Guid DraftPhoto);

    /// <summary>
    /// A member with something in every data set, through the route that writes it where there is one;
    /// somebody who answered their events and waits behind them for a place at another; and an organiser
    /// whose events and organisations the member took part in.
    /// </summary>
    private async Task<World> SeedAsync()
    {
        var member = await PersonAsync();
        var attendee = await PersonAsync();
        var organiser = await PersonAsync();

        // Their own.
        var photo = await UploadAsync(member.Client);
        var upcoming = await PublishedEventAsync(member, photo: photo);
        await RespondAsync(attendee, upcoming, "Going", partySize: 2);

        var past = await PublishedEventAsync(member);
        await RespondAsync(attendee, past, "Going", partySize: 2);
        await EndAsync(past);

        var draftPhoto = await UploadAsync(member.Client);
        var draft = await EventAsync(member, photo: draftPhoto);

        var deleted = await PublishedEventAsync(member);
        (await member.Client.DeleteAsync($"{Root}/events/{deleted.Value}")).EnsureSuccessStatusCode();

        var series = await SeriesAsync(member, publish: true, count: 3);
        var firstDate = (await DatesAsync(series))[0].Id;
        await RespondAsync(attendee, firstDate, "Going");

        var draftSeries = await SeriesAsync(member, publish: false, count: 2);

        // The organiser's: a full event with a place held by the member and somebody waiting for it...
        var organisersEvent = await PublishedEventAsync(organiser, capacity: 2);
        await RespondAsync(member, organisersEvent, "Going", partySize: 2, note: "We may be late.");
        await RespondAsync(attendee, organisersEvent, "Going");
        (await ResponseAsync(organisersEvent, attendee.Id))!.Status.Should().Be(RsvpStatus.Waitlisted);
        await BillAsync(organiser, organisersEvent, member.Id);

        // ...one the member went to...
        var organisersPast = await PublishedEventAsync(organiser);
        await RespondAsync(member, organisersPast, "Going");
        await EndAsync(organisersPast, arrived: member.Id);

        // ...an organisation the member organises for, is named on and has been asked to take over, and one
        // that has invited them.
        var body = await OrganisationAsync(organiser);
        await OfferAsync(body, organiser, await JoinAsync(body, organiser, member, "Organizer"));
        await LeaderAsync(organiser, body, member.Id);
        var forTheBody = await PublishedEventAsync(member, organisation: body);
        await RespondAsync(attendee, forTheBody, "Going");

        var invitedBy = await OrganisationAsync(organiser);
        await InviteAsync(invitedBy, organiser, member, "Member");

        await ReportAsync(member, organisersEvent, "Nobody answers the phone.");
        await WithContextAsync(async db =>
            (await db.Set<CommunityEvent>().SingleAsync(row => row.Id == organisersEvent))
                .AddModerationNote(Guid.NewGuid(), UserId.From(member.Id), "Staff only.", DateTimeOffset.UtcNow));

        await Factory.DrainOutboxAsync();

        return new World(
            member, attendee, organiser, upcoming, past, draft, deleted, series, firstDate, draftSeries,
            organisersEvent, organisersPast, body, forTheBody, invitedBy, photo, draftPhoto);
    }

    private async Task<Person> PersonAsync()
    {
        var (_, auth) = await RegisterVerifiedMemberAsync();

        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.Tokens.AccessToken);

        return new Person(auth.User.Id, client);
    }

    private static object Contact => new { phone = Phone, whatsApp = Phone, email = "amara@example.test", contactName = ContactName };

    private static async Task<CommunityEventId> EventAsync(
        Person organiser, OrganizationId? organisation = null, int? capacity = null, Guid? photo = null)
    {
        var starts = DateTimeOffset.UtcNow.AddDays(14);

        return CommunityEventId.From(await ReadIdAsync(await organiser.Client.PostAsJsonAsync($"{Root}/events", new
        {
            title = $"Supper {Guid.NewGuid():N}",
            summary = "An evening for the privacy suite.",
            categoryKey = "community-meeting",
            organizationId = organisation?.Value,
            startsAt = starts,
            endsAt = starts.AddHours(3),
            countryCode = "GB",
            cityName = "London",
            venue = new { name = "Community Hall", addressLine1 = "1 High Street" },
            capacity,
            requiresRsvp = true,
            hostName = HostName,
            contact = Contact,
            media = photo is { } id ? new[] { new { mediaId = id, role = "Cover" } } : null
        }, JsonOptions), "eventId"));
    }

    private static async Task<CommunityEventId> PublishedEventAsync(
        Person organiser, OrganizationId? organisation = null, int? capacity = null, Guid? photo = null)
    {
        var id = await EventAsync(organiser, organisation, capacity, photo);

        var published = await organiser.Client.PostAsJsonAsync($"{Root}/events/{id.Value}/publish", new { }, JsonOptions);
        published.IsSuccessStatusCode.Should().BeTrue(await published.Content.ReadAsStringAsync());

        return id;
    }

    private static async Task<EventSeriesId> SeriesAsync(Person organiser, bool publish, int count) =>
        EventSeriesId.From(await ReadIdAsync(await organiser.Client.PostAsJsonAsync($"{Root}/events/series", new
        {
            title = $"Weekly Meetup {Guid.NewGuid():N}",
            summary = "A gathering for the privacy suite.",
            categoryKey = "community-meeting",
            startDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(7)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            startTime = "19:00:00",
            durationMinutes = 120,
            timeZoneId = "Europe/London",
            recurrence = new { frequency = "Weekly", interval = 1, endKind = "AfterCount", count },
            countryCode = "GB",
            cityName = "London",
            venue = new { name = "Community Hall", addressLine1 = "1 High Street" },
            requiresRsvp = true,
            hostName = HostName,
            contact = Contact,
            publish
        }, JsonOptions), "seriesId"));

    private static async Task RespondAsync(
        Person person, CommunityEventId eventId, string status, int partySize = 1, string? note = null)
    {
        var response = await person.Client.PutAsJsonAsync(
            $"{Root}/events/{eventId.Value}/rsvp", new { status, partySize, note }, JsonOptions);
        response.IsSuccessStatusCode.Should().BeTrue(await response.Content.ReadAsStringAsync());
    }

    /// <summary>
    /// Puts an event behind everybody, as the calendar and the completion sweep would: it took place
    /// yesterday, it is complete, and whoever arrived is recorded as having been there.
    /// </summary>
    private Task EndAsync(CommunityEventId id, Guid? arrived = null) =>
        WithContextAsync(async db =>
        {
            var now = DateTimeOffset.UtcNow;
            var communityEvent = await db.Set<CommunityEvent>().SingleAsync(row => row.Id == id);

            communityEvent.Reschedule(
                    EventSchedule.Create(now.AddDays(-1), now.AddDays(-1).AddHours(3), "UTC").Value, null, null, now)
                .IsSuccess.Should().BeTrue();

            if (arrived is { } person)
            {
                var response = await db.Set<EventRsvp>()
                    .SingleAsync(row => row.EventId == id && row.AttendeeUserId == UserId.From(person));

                response.CheckIn(CheckInMethod.Manual, Guid.NewGuid(), now.AddDays(-1)).IsSuccess.Should().BeTrue();
                response.Settle(Guid.NewGuid(), now).IsSuccess.Should().BeTrue();
            }

            communityEvent.Complete(now).IsSuccess.Should().BeTrue();
        });

    /// <summary>Two speakers, one of them the member, and a programme that names both in text.</summary>
    private static async Task BillAsync(Person organiser, CommunityEventId eventId, Guid member)
    {
        (await organiser.Client.PutAsJsonAsync($"{Root}/events/{eventId.Value}/speakers", new
        {
            speakers = new object[]
            {
                new { name = "Amara Okafor", title = "Treasurer", biography = "Has lived here for ten years.", memberUserId = member },
                new { name = "Kofi Mensah", title = "Solicitor" }
            }
        }, JsonOptions)).EnsureSuccessStatusCode();

        (await organiser.Client.PutAsJsonAsync($"{Root}/events/{eventId.Value}/agenda", new
        {
            items = new object[]
            {
                new { title = "Welcome", speakerName = "Amara Okafor" },
                new { title = "Questions", speakerName = "Kofi Mensah", startOffsetMinutes = 30 }
            }
        }, JsonOptions)).EnsureSuccessStatusCode();
    }

    private static async Task<OrganizationId> OrganisationAsync(Person owner, bool contact = false)
    {
        var id = OrganizationId.From(await ReadIdAsync(await owner.Client.PostAsJsonAsync($"{Root}/organizations", new
        {
            name = $"Privacy Association {Guid.NewGuid():N}",
            summary = "A body for the privacy suite.",
            organizationTypeKey = "cultural-association",
            countryCode = "GB",
            cityName = "London",
            mission = "To look after each other.",
            latitude = contact ? 51.5 : (double?)null,
            longitude = contact ? -0.1 : (double?)null,
            contact = contact ? Contact : null,
            socialLinks = contact ? new { facebook = "https://facebook.example/amara" } : null
        }, JsonOptions), "organizationId"));

        var published = await owner.Client.PostAsJsonAsync($"{Root}/organizations/{id.Value}/publish", new { }, JsonOptions);
        published.IsSuccessStatusCode.Should().BeTrue(await published.Content.ReadAsStringAsync());

        return id;
    }

    private static async Task LeaderAsync(Person owner, OrganizationId organisation, Guid member) =>
        (await owner.Client.PutAsJsonAsync($"{Root}/organizations/{organisation.Value}/leaders", new
        {
            leaders = owner.Id == member
                ? new object[] { new { name = "Amara Okafor", role = "Chair", memberUserId = member } }
                :
                [
                    new { name = "Ngozi Bello", role = "Chair" },
                    new { name = "Amara Okafor", role = "Secretary", memberUserId = member }
                ]
        }, JsonOptions)).EnsureSuccessStatusCode();

    private static Task<Guid> InviteAsync(OrganizationId organisation, Person owner, Person invited, string role) =>
        InvitationAsync(owner.Client.PostAsJsonAsync(
            $"{Root}/organizations/{organisation.Value}/members/invitations", new { memberUserId = invited.Id, role }, JsonOptions));

    private static async Task<Guid> InvitationAsync(Task<HttpResponseMessage> response) =>
        await ReadIdAsync(await response, "membershipId");

    private static async Task<Guid> JoinAsync(OrganizationId organisation, Person owner, Person invited, string role)
    {
        var membership = await InviteAsync(organisation, owner, invited, role);

        var accepted = await invited.Client.PostAsJsonAsync(
            $"{Root}/organizations/{organisation.Value}/members/{membership}/decision", new { approve = true }, JsonOptions);
        accepted.IsSuccessStatusCode.Should().BeTrue(await accepted.Content.ReadAsStringAsync());

        return membership;
    }

    private static async Task OfferAsync(OrganizationId organisation, Person owner, Guid membershipId)
    {
        var response = await owner.Client.PostAsJsonAsync(
            $"{Root}/organizations/{organisation.Value}/ownership-offers", new { membershipId, message = OfferMessage }, JsonOptions);
        response.IsSuccessStatusCode.Should().BeTrue(await response.Content.ReadAsStringAsync());
    }

    /// <summary>Which of these events the module still has a report about.</summary>
    private Task<List<Guid>> ReportedAsync(params CommunityEventId[] events)
    {
        var ids = events.Select(id => id.Value).ToList();

        return Factory.ReadAsync(db => db.Set<CommunityLifeReport>().AsNoTracking()
            .Where(row => ids.Contains(row.SubjectId))
            .Select(row => row.SubjectId)
            .ToListAsync());
    }

    private static async Task ReportAsync(Person reporter, CommunityEventId eventId, string detail)
    {
        var response = await reporter.Client.PostAsJsonAsync(
            $"{Root}/events/{eventId.Value}/reports", new { reason = "Other", detail }, JsonOptions);
        response.IsSuccessStatusCode.Should().BeTrue(await response.Content.ReadAsStringAsync());
    }

    private static async Task<Guid> UploadAsync(HttpClient client)
    {
        using var form = new MultipartFormDataContent();
        using var file = new ByteArrayContent(OnePixelPng);

        file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(file, "file", "pixel.png");
        form.Add(new StringContent("image"), "kind");

        var response = await client.PostAsync("/api/v1/media/uploads/direct", form);
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.Created, body);

        using var document = JsonDocument.Parse(body);
        var data = document.RootElement.GetProperty("data");

        return (data.TryGetProperty("mediaId", out var mediaId) ? mediaId : data.GetProperty("id")).GetGuid();
    }

    private async Task WithContextAsync(Func<DiasporaDbContext, Task> change)
    {
        using var scope = Factory.Services.CreateScope();

        await change(scope.ServiceProvider.GetRequiredService<DiasporaDbContext>());
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
    }

    private static async Task<Guid> ReadIdAsync(HttpResponseMessage response, string property)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.IsSuccessStatusCode.Should().BeTrue(body);

        using var document = JsonDocument.Parse(body);

        return document.RootElement.GetProperty("data").GetProperty(property).GetGuid();
    }
}
