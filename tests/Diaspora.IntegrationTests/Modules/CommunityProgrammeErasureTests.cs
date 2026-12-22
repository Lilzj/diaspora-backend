using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.Contracts.CommunityProgramme.V1.Events;
using Diaspora.Domain.Abstractions;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.CommunityProgramme;
using Diaspora.Modules.CommunityProgramme.Application.Services;
using Diaspora.Modules.CommunityProgramme.Domain.Announcements;
using Diaspora.Modules.CommunityProgramme.Domain.Communities;
using Diaspora.Modules.CommunityProgramme.Domain.Enums;
using Diaspora.Modules.CommunityProgramme.Domain.Identifiers;
using Diaspora.Modules.CommunityProgramme.Domain.Memberships;
using Diaspora.Modules.CommunityProgramme.Domain.Polls;
using Diaspora.Modules.CommunityProgramme.Domain.Volunteering;
using Diaspora.Modules.CommunityProgramme.Infrastructure.Privacy;
using Diaspora.Modules.Notifications.Domain.Notifications;
using Diaspora.Persistence;
using Diaspora.Persistence.Auditing;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using CommunityAggregate = Diaspora.Modules.CommunityProgramme.Domain.Communities.Community;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// Account erasure and data export reach the rest of CommunityProgramme — 22 Dec 2026, PR 4b: community and
/// programme memberships, ownership offers and closure requests, volunteering, polls and announcements. What
/// came before, governance and initiatives, is in <see cref="CommunityProgrammePrivacyTests"/>.
/// <para>
/// The member leaves and is counted out; a community only they were in is closed; a shift they had promised
/// to work is given up, and whoever posted the work is told; the hours they did work stay the organisation's.
/// Their votes still count and can no longer be traced to them. What they posted and asked stays without a
/// name on it.
/// </para>
/// </summary>
[Collection(CommunityCollection.Name)]
public sealed class CommunityProgrammeErasureTests : PooledIdentityTestBase
{
    private const string Module = "CommunityProgramme";
    private const string Root = "/api/v1/communities";
    private const string CommunityLife = "/api/v1/community-life";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>Data sets the erasure keeps unchanged, which report the same on every run.</summary>
    private static readonly string[] KeptDataSets =
        ["communities you own that have other members", "programme memberships you paid for"];

    public CommunityProgrammeErasureTests(CustomWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task Erasure_ends_what_the_member_belonged_to_and_leaves_what_others_rely_on_without_them()
    {
        var world = await SeedAsync();
        var member = UserId.From(world.Member.Id);

        var joinedBefore = await CommunityAsync(world.Joined);
        var resultsBefore = await TallyAsync(world.NamedPoll);
        var anonymousBefore = await TallyAsync(world.AnonymousPoll);
        var fingerprint = Fingerprint(world.AnonymousPoll, member);

        (await Factory.ReadAsync(db => db.Set<PollResponse>().CountAsync(row => row.VoterFingerprint == fingerprint)))
            .Should().Be(1, "an anonymous answer can be found by whoever holds the key and the member's identifier");

        var preview = await Factory.PreviewModuleAsync(Module, world.Member.Id);

        preview.Outcome("community memberships").Should().Be((ErasureOutcome.Deleted, 3), "joined, followed and owned");
        preview.Outcome("communities you own that have other members").Should().Be((ErasureOutcome.NothingHeld, 0));
        preview.Outcome("programme memberships").Should().Be((ErasureOutcome.Deleted, 1));
        preview.Outcome("programme memberships you paid for").Should().Be((ErasureOutcome.Retained, 1));
        preview.Result("programme memberships you paid for").Reason.Should().StartWith("Financial records are kept for 7 years");
        preview.Outcome("offers to hand over a community").Should().Be((ErasureOutcome.Anonymized, 1));
        preview.Outcome("requests to close a community").Should().Be((ErasureOutcome.Anonymized, 1));
        preview.Outcome("volunteer applications").Should().Be((ErasureOutcome.Deleted, 1), "the one no shift came of");
        preview.Outcome("volunteer shifts and hours").Should().Be((ErasureOutcome.Anonymized, 2));
        preview.Outcome("volunteer certificates").Should().Be((ErasureOutcome.Deleted, 1));
        preview.Outcome("volunteer work you posted").Should().Be((ErasureOutcome.Anonymized, 1));
        preview.Outcome("volunteer work you drafted").Should().Be((ErasureOutcome.NothingHeld, 0));
        preview.Outcome("poll responses").Should().Be((ErasureOutcome.Anonymized, 2), "the named one and the anonymous one");
        preview.Outcome("poll invitations").Should().Be((ErasureOutcome.Deleted, 1));
        preview.Outcome("polls you created").Should().Be((ErasureOutcome.Anonymized, 1));
        preview.Outcome("polls you created that nobody else answered").Should().Be((ErasureOutcome.Deleted, 1));
        preview.Outcome("announcements published").Should().Be((ErasureOutcome.Anonymized, 1));
        preview.Outcome("authorship stamps on community, volunteering and poll records").Outcome.Should().Be(ErasureOutcome.Anonymized);

        preview.Should().OnlyContain(result => result.Outcome != ErasureOutcome.Retained
            || !string.IsNullOrWhiteSpace(result.Reason), "a retained set always says why");

        preview.ShouldMatchErasure(await Factory.EraseModuleAsync(Module, world.Member.Id));

        // The communities: one member fewer; one closed, with nobody left in it to be told.
        (await CommunityAsync(world.Joined)).MemberCount.Should().Be(joinedBefore.MemberCount - 1);

        var alone = await CommunityAsync(world.Alone);
        alone.Status.Should().Be(CommunityStatus.Archived);
        alone.StatusReason.Should().Be("The only person in it deleted their account.");
        alone.MemberCount.Should().Be(0);

        (await Factory.ReadAsync(db => db.Set<CommunityMembership>().CountAsync(row => row.MemberId == member))).Should().Be(0);

        // What was open between them and whoever runs a community.
        var offer = await Factory.ReadAsync(db => db.Set<CommunityOwnershipTransfer>().AsNoTracking().SingleAsync(row => row.Id == world.Offer));
        offer.Status.Should().Be(CommunityOwnershipTransferStatus.Declined);
        offer.OfferedTo.Should().Be(UserId.Empty);
        offer.OfferedBy.Should().Be(UserId.From(world.Other.Id), "the other side of it is theirs");
        offer.Message.Should().Be("Would you take it on?");

        var request = await Factory.ReadAsync(db => db.Set<CommunityDeletionRequest>().AsNoTracking()
            .SingleAsync(row => row.CommunityId == world.Alone));
        request.Status.Should().Be(CommunityDeletionStatus.Withdrawn);
        request.RequestedBy.Should().Be(UserId.Empty);

        // The programmes: the free one is gone; the one paid for has ended and stays with the payment.
        var paid = await Factory.ReadAsync(db => db.Set<ProgrammeMembership>().AsNoTracking()
            .SingleAsync(row => row.MemberUserId == member));
        paid.Id.Should().Be(world.PaidMembership);
        paid.Status.Should().Be(ProgrammeMembershipStatus.Cancelled);

        // Volunteering: a shift given up, hours kept, and nobody named on either.
        var promised = await AssignmentAsync(world.PromisedShift);
        promised.Status.Should().Be(VolunteerAssignmentStatus.Cancelled);
        promised.VolunteerUserId.Should().Be(UserId.Empty);

        var worked = await AssignmentAsync(world.WorkedShift);
        worked.Status.Should().Be(VolunteerAssignmentStatus.Completed);
        worked.ConfirmedHours.Should().Be(3.5m, "the organisation keeps the hours");
        worked.VolunteerUserId.Should().Be(UserId.Empty);

        var applications = await Factory.ReadAsync(db => db.Set<VolunteerApplication>().AsNoTracking()
            .Where(row => row.Id == promised.ApplicationId || row.Id == worked.ApplicationId)
            .ToListAsync());
        applications.Should().HaveCount(2, "each shift still points at the application it came from");
        applications.Should().OnlyContain(row => row.VolunteerUserId == UserId.From(row.Id.Value) && row.Answers.Count == 0);

        (await Factory.ReadAsync(db => db.Set<VolunteerApplication>().CountAsync(row => row.VolunteerUserId == member))).Should().Be(0);
        (await Factory.ReadAsync(db => db.Set<VolunteerApplication>().CountAsync(row => row.OpportunityId == world.AskedAbout))).Should().Be(0);
        (await Factory.ReadAsync(db => db.Set<VolunteerCertificate>().CountAsync(row => row.VolunteerUserId == member))).Should().Be(0);

        (await OpportunityAsync(world.Promised)).FilledCount.Should().Be(0, "the place is free again");

        var posted = await OpportunityAsync(world.Posted);
        posted.CreatedByUserId.Should().Be(UserId.Empty);
        posted.Status.Should().Be(VolunteerOpportunityStatus.Published, "the organisation still has somebody to run it");
        posted.Title.Should().Be("Drivers for the elders' lunch");

        // The votes: every result as it was, and nothing that leads back to them.
        (await TallyAsync(world.NamedPoll)).Should().BeEquivalentTo(resultsBefore);
        (await TallyAsync(world.AnonymousPoll)).Should().BeEquivalentTo(anonymousBefore);

        (await Factory.ReadAsync(db => db.Set<PollResponse>().CountAsync(row =>
                row.VoterUserId == member || row.VoterFingerprint == fingerprint)))
            .Should().Be(0);
        (await Factory.ReadAsync(db => db.Set<PollResponse>().AsNoTracking()
                .Where(row => row.PollId == world.NamedPoll || row.PollId == world.AnonymousPoll)
                .Select(row => row.IdempotencyKey)
                .ToListAsync()))
            .Should().NotContain(key => key != null && key.Contains(world.Member.Id.ToString("N")), "the key has the voter in it");

        (await PollAsync(world.AnsweredPoll))!.CreatedByUserId.Should().Be(UserId.Empty);
        (await PollAsync(world.UnansweredPoll)).Should().BeNull();
        (await Factory.ReadAsync(db => db.Set<PollResponse>().CountAsync(row => row.PollId == world.UnansweredPoll)))
            .Should().Be(0, "their own answer went with the question");
        (await PollAsync(world.InvitedPoll))!.Invitees.Select(invitee => invitee.UserId.Value).Should().Equal(world.Other.Id);

        var announcement = await Factory.ReadAsync(db => db.Set<CommunityAnnouncement>().IgnoreQueryFilters().AsNoTracking()
            .SingleAsync(row => row.Id == world.Announcement));
        announcement.PublishedByUserId.Should().Be(UserId.Empty);
        announcement.Body.Should().Be("Saturday, in the hall.");

        await NoStampNamesAsync(world.Member.Id);

        // Everybody else's part in all of it is as it was.
        (await Factory.ReadAsync(db => db.Set<PollResponse>().CountAsync(row => row.VoterUserId == UserId.From(world.Other.Id))))
            .Should().Be(2);
        (await CommunityMembersAsync(world.Joined)).Should().Contain(world.Other.Id);
    }

    [Fact]
    public async Task A_second_erasure_reports_only_what_stays_and_a_member_who_held_nothing_reports_nothing()
    {
        var world = await SeedAsync();

        var first = await Factory.EraseModuleAsync(Module, world.Member.Id);
        var again = await Factory.EraseModuleAsync(Module, world.Member.Id);

        again.Where(result => !KeptDataSets.Contains(result.DataSet)).ToList().ShouldHoldNothing();
        again.Outcome("programme memberships you paid for")
            .Should().Be(first.Outcome("programme memberships you paid for")).And.Be((ErasureOutcome.Retained, 1));

        (await Factory.EraseModuleAsync(Module, (await PersonAsync()).Id)).ShouldHoldNothing();
    }

    /// <summary>
    /// Whoever posted the work has somebody else to find, and the owner of a community has somebody else to
    /// ask. Nobody is told that a community with nobody in it closed. And nothing that answers any of it writes
    /// about the member, erased by then.
    /// </summary>
    [Fact]
    public async Task The_people_it_leaves_something_to_do_are_told_and_nothing_delivered_afterwards_names_the_member()
    {
        var world = await SeedAsync();

        await Factory.EraseModuleAsync(Module, world.Member.Id);

        var pending = await Factory.PendingOutboxAsync(limit: 500);
        var raised = pending.Select(message => message.EventType.Split('.')[^1]).ToHashSet();

        raised.Should().Contain(
            [nameof(VolunteerAssignmentWithdrawnIntegrationEvent), nameof(CommunityOwnershipDecidedIntegrationEvent)]);
        raised.Should().NotContain(nameof(CommunityDeletedIntegrationEvent));

        pending.Single(message => message.EventType == typeof(VolunteerAssignmentWithdrawnIntegrationEvent).FullName)
            .Payload.Should().NotContain(world.Member.Id.ToString(), "the roster says who, not the message");

        await Factory.EraseAccountAsync(world.Member.Id);
        var before = await Factory.FootprintAsync(world.Member.Id);

        await Factory.DrainOutboxAsync();

        var told = await NotificationsAsync(world.Organiser.Id, "communities.volunteer.assignment.withdrawn");
        told.Should().ContainSingle().Which.Content.Body.Should().Contain("Morning stewards").And.NotContain("Amara");

        (await NotificationsAsync(world.Other.Id, "communities.ownership.declined")).Should().ContainSingle();

        (await Factory.FootprintAsync(world.Member.Id)).Should().Be(before);
    }

    /// <summary>
    /// CommunityLife erases first and closes the organisation, and its memberships are gone by the time this
    /// module is asked who is left to run the work. The answer has to be the one the preview gave while they
    /// were still there: the work is off, whoever posted it, and everybody who had offered is told.
    /// </summary>
    [Fact]
    public async Task Volunteer_work_of_a_closed_organisation_is_called_off_and_the_applicants_are_told()
    {
        var member = await PersonAsync();
        var former = await PersonAsync();
        var accepted = await PersonAsync();
        var waiting = await PersonAsync();

        var body = await OrganisationAsync(member);
        var membership = await JoinOrganisationAsync(body, member, former, "Organizer");

        var theirs = await OpportunityAsync(member, body, "Hall cleaners");
        var formers = await OpportunityAsync(former, body, "Leaflet runners");
        var draft = await OpportunityAsync(member, body, "An idea", publish: false);

        var taken = await ApplyAsync(accepted, theirs);
        await DecideAsync(member, taken, "approve");
        var shift = await AssignAsync(member, taken, theirs);
        var unanswered = await ApplyAsync(waiting, formers);

        // The other organiser is no longer in the organisation; the work they posted for it still is.
        (await member.Client.DeleteAsync($"{CommunityLife}/organizations/{body}/members/{membership}")).EnsureSuccessStatusCode();
        await Factory.DrainOutboxAsync();

        var preview = await Factory.PreviewModuleAsync(Module, member.Id);
        preview.Outcome("volunteer work you posted").Should().Be((ErasureOutcome.Anonymized, 1));
        preview.Outcome("volunteer work you drafted").Should().Be((ErasureOutcome.Deleted, 1));

        await Factory.EraseModuleAsync("CommunityLife", member.Id);
        preview.ShouldMatchErasure(await Factory.EraseModuleAsync(Module, member.Id));

        foreach (var work in new[] { theirs, formers })
        {
            (await OpportunityAsync(work.Id)).Status.Should().Be(VolunteerOpportunityStatus.Cancelled);
        }

        (await OpportunityAsync(theirs.Id)).CreatedByUserId.Should().Be(UserId.Empty);
        (await OpportunityAsync(formers.Id)).CreatedByUserId.Should().Be(UserId.From(former.Id), "another member's name is not ours to take off");
        (await Factory.ReadAsync(db => db.Set<VolunteerOpportunity>().IgnoreQueryFilters().CountAsync(row => row.Id == draft.Id)))
            .Should().Be(0, "nobody else ever saw it, and nobody is left to finish it");

        (await ApplicationAsync(taken)).Should().Match<VolunteerApplication>(row =>
            row.Status == VolunteerApplicationStatus.Cancelled && row.VolunteerUserId == UserId.From(accepted.Id)
            && row.DecisionReason == "The organisation has closed, so this is no longer happening.");
        (await ApplicationAsync(unanswered)).Status.Should().Be(VolunteerApplicationStatus.Rejected);
        (await AssignmentAsync(shift)).Status.Should().Be(VolunteerAssignmentStatus.Cancelled);

        await Factory.DrainOutboxAsync();

        foreach (var (person, application) in new[] { (accepted, taken), (waiting, unanswered) })
        {
            (await NotificationsAsync(person.Id, "communities.volunteer.application.decided"))
                .Should().Contain(message => message.Source.SubjectId == application.Value.ToString());
        }
    }

    /// <summary>
    /// The deletion of the account is refused while the member owns a community others belong to, so this is
    /// only what the provider answers if it is asked all the same.
    /// </summary>
    [Fact]
    public async Task A_community_with_other_members_keeps_its_owner()
    {
        var owner = await PersonAsync();
        var other = await PersonAsync();

        var community = await FoundAsync(owner, "Privacy with others");
        await JoinAsync(other, community);

        var preview = await Factory.PreviewModuleAsync(Module, owner.Id);
        var erased = await Factory.EraseModuleAsync(Module, owner.Id);
        preview.ShouldMatchErasure(erased);

        erased.Result("communities you own that have other members").Should().Match<ErasureResult>(result =>
            result.Outcome == ErasureOutcome.Retained && result.RecordsAffected == 1 && result.Reason != null);
        erased.Outcome("community memberships").Should().Be((ErasureOutcome.NothingHeld, 0));

        (await CommunityAsync(community.Id)).Status.Should().Be(CommunityStatus.Active);
        (await CommunityMembersAsync(community.Id)).Should().BeEquivalentTo([owner.Id, other.Id]);
    }

    /// <summary>
    /// No sweep counts volunteer places again. A run that ended the member's shift and stopped has left the
    /// place taken, and the next one is the only thing that will ever free it.
    /// </summary>
    [Fact]
    public async Task A_run_that_stopped_before_the_places_were_counted_again_is_finished_by_the_next()
    {
        var organiser = await PersonAsync();
        var volunteer = await PersonAsync();
        var body = await OrganisationAsync(organiser);
        var work = await OpportunityAsync(organiser, body, "Morning stewards");
        var application = await ApplyAsync(volunteer, work);
        await DecideAsync(organiser, application, "approve");
        await AssignAsync(organiser, application, work);
        (await OpportunityAsync(work.Id)).FilledCount.Should().Be(1);

        await WithContextAsync(async db =>
        {
            (await db.Set<VolunteerAssignment>().SingleAsync(row => row.ApplicationId == application))
                .Withdraw(DateTimeOffset.UtcNow).IsSuccess.Should().BeTrue();
            (await db.Set<VolunteerApplication>().SingleAsync(row => row.Id == application))
                .MoveTo(VolunteerApplicationStatus.Withdrawn, DateTimeOffset.UtcNow).IsSuccess.Should().BeTrue();
        });
        (await OpportunityAsync(work.Id)).FilledCount.Should().Be(1, "the count is only taken when somebody asks for it");

        await Factory.EraseModuleAsync(Module, volunteer.Id);

        var free = await OpportunityAsync(work.Id);
        free.FilledCount.Should().Be(0);
        free.Shifts.Should().OnlyContain(shift => shift.FilledCount == 0);
    }

    /// <summary>An opportunity takes one application a person, which one shared "nobody" would break.</summary>
    [Fact]
    public async Task Two_erased_volunteers_on_the_same_work_do_not_collide()
    {
        var organiser = await PersonAsync();
        var first = await PersonAsync();
        var second = await PersonAsync();

        var body = await OrganisationAsync(organiser);
        var work = await OpportunityAsync(organiser, body, "Morning stewards");

        foreach (var volunteer in new[] { first, second })
        {
            var application = await ApplyAsync(volunteer, work);
            await DecideAsync(organiser, application, "approve");
            await AssignAsync(organiser, application, work);
        }

        await Factory.EraseModuleAsync(Module, first.Id);
        await Factory.EraseModuleAsync(Module, second.Id);

        var left = await Factory.ReadAsync(db => db.Set<VolunteerApplication>().AsNoTracking()
            .Where(row => row.OpportunityId == work.Id)
            .ToListAsync());

        left.Should().HaveCount(2);
        left.Select(row => row.VolunteerUserId).Should().OnlyHaveUniqueItems()
            .And.NotContain([UserId.Empty, UserId.From(first.Id), UserId.From(second.Id)]);
    }

    /// <summary>
    /// The scrub goes over a list of types, and a table added next year would not be on it. The model says what
    /// the module stamps.
    /// </summary>
    [Fact]
    public async Task The_authorship_stamps_are_counted_and_cleared_on_every_audited_table_the_module_has()
    {
        using var scope = Factory.Services.CreateScope();

        var recorded = new RecordingScrubber();
        var provider = ActivatorUtilities.CreateInstance<CommunityProgrammeDataErasureProvider>(scope.ServiceProvider, recorded);
        var nobody = Guid.NewGuid();

        await provider.PreviewAsync(nobody);
        await provider.EraseAsync(nobody);

        var audited = AuditedTypes(scope.ServiceProvider.GetRequiredService<DiasporaDbContext>()).Select(type => type.ClrType).ToList();

        audited.Should().NotBeEmpty();
        recorded.Counted.Should().OnlyHaveUniqueItems().And.Subject.Distinct().Should().BeEquivalentTo(audited);
        recorded.Scrubbed.Should().BeEquivalentTo(audited);
    }

    [Fact]
    public async Task Export_gives_back_what_the_member_belonged_to_did_and_asked()
    {
        var world = await SeedAsync();

        var sections = await Factory.ExportModuleAsync(Module, world.Member.Id);

        var memberships = sections.Records("community memberships");
        memberships.Select(record => record["state"]).Should().BeEquivalentTo(["Member", "Following", "Member"]);
        memberships.Should().ContainSingle(record => ((List<string>)record["roles"]!).Contains("Owner"));

        var programme = sections.Records("programme memberships");
        programme.Should().HaveCount(2);
        programme.Should().OnlyContain(record => ((List<Dictionary<string, object?>>)record["history"]!).Count > 0);

        sections.Records("offers to hand over a community").Should().ContainSingle().Which.Should().Match<IReadOnlyDictionary<string, object?>>(
            record => !(bool)record["youOffered"]! && (string?)record["message"] == "Would you take it on?");
        sections.Records("requests to close a community").Should().ContainSingle()
            .Which["reason"].Should().Be("There is nobody else in it.");

        var applications = sections.Records("volunteer applications");
        applications.Should().HaveCount(3);
        applications.Should().Contain(record => ((List<Dictionary<string, object?>>)record["answers"]!)
            .Any(answer => (string?)answer["answer"] == "I want to help."));

        sections.Records("volunteer shifts and hours").Select(record => record["confirmedHours"])
            .Should().BeEquivalentTo(new object?[] { 3.5m, null });
        sections.Records("volunteer certificates").Should().ContainSingle().Which["hours"].Should().Be(3.5m);
        sections.Records("volunteer work you posted").Should().ContainSingle()
            .Which["title"].Should().Be("Drivers for the elders' lunch");

        var answers = sections.Records("poll responses");
        answers.Should().HaveCount(2, "the named poll and their own; an anonymous poll keeps no record of who answered");
        answers.Should().Contain(record => (string?)record["question"] == "Move the meeting?"
            && ((List<string>)record["chosen"]!).SequenceEqual(new[] { "Yes" }));

        sections.Records("polls you created").Should().HaveCount(2);
        sections.Records("announcements published").Should().ContainSingle().Which["body"].Should().Be("Saturday, in the hall.");

        var values = sections.AllValues();
        values.Should().NotContain(world.Other.Id.ToString());
        values.Should().NotContain(world.Organiser.Id.ToString());
        sections.AllKeys().Should().NotContain(
            ["decidedBy", "decidedByUserId", "confirmedByUserId", "reviewedBy", "offeredBy", "offeredTo", "voterFingerprint", "idempotencyKey", "memberCount"]);
    }

    // ── What is stored ───────────────────────────────────────────────────────────────────────

    private Task<CommunityAggregate> CommunityAsync(CommunityId id) =>
        Factory.ReadAsync(db => db.Set<CommunityAggregate>().AsNoTracking().SingleAsync(row => row.Id == id));

    private Task<List<Guid>> CommunityMembersAsync(CommunityId id) =>
        Factory.ReadAsync(async db => (await db.Set<CommunityMembership>().AsNoTracking()
                .Where(row => row.CommunityId == id && row.State == CommunityMembershipState.Member)
                .ToListAsync())
            .ConvertAll(row => row.MemberId.Value));

    private Task<VolunteerOpportunity> OpportunityAsync(VolunteerOpportunityId id) =>
        Factory.ReadAsync(db => db.Set<VolunteerOpportunity>().IgnoreQueryFilters().AsNoTracking().SingleAsync(row => row.Id == id));

    private Task<VolunteerApplication> ApplicationAsync(VolunteerApplicationId id) =>
        Factory.ReadAsync(db => db.Set<VolunteerApplication>().AsNoTracking().SingleAsync(row => row.Id == id));

    private Task<VolunteerAssignment> AssignmentAsync(VolunteerAssignmentId id) =>
        Factory.ReadAsync(db => db.Set<VolunteerAssignment>().AsNoTracking().SingleAsync(row => row.Id == id));

    private Task<CommunityPoll?> PollAsync(CommunityPollId id) =>
        Factory.ReadAsync(db => db.Set<CommunityPoll>().IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(row => row.Id == id));

    private Task<List<Notification>> NotificationsAsync(Guid recipient, string template) =>
        Factory.ReadAsync(db => db.Set<Notification>().AsNoTracking()
            .Where(row => row.RecipientUserId == UserId.From(recipient) && row.TemplateKey == template)
            .ToListAsync());

    /// <summary>How many chose each option, counted from the answers themselves.</summary>
    private Task<Dictionary<Guid, int>> TallyAsync(CommunityPollId id) =>
        Factory.ReadAsync(async db => (await db.Set<PollResponse>().AsNoTracking().Where(row => row.PollId == id).ToListAsync())
            .SelectMany(row => row.Selections)
            .GroupBy(selection => selection.OptionId.Value)
            .ToDictionary(group => group.Key, group => group.Count()));

    private string Fingerprint(CommunityPollId poll, UserId voter)
    {
        using var scope = Factory.Services.CreateScope();

        return scope.ServiceProvider.GetRequiredService<PollAudienceResolver>().Fingerprint(poll, voter);
    }

    private static List<Microsoft.EntityFrameworkCore.Metadata.IEntityType> AuditedTypes(DiasporaDbContext db) =>
    [
        .. db.Model.GetEntityTypes().Where(type =>
            type.GetSchema() == CommunityProgrammeModuleMetadata.Schema
            && typeof(IAuditableEntity).IsAssignableFrom(type.ClrType))
    ];

    /// <summary>No row of any audited table of the module's has the member in a stamp.</summary>
    private Task<bool> NoStampNamesAsync(Guid userId) =>
        Factory.ReadAsync(async db =>
        {
            foreach (var type in AuditedTypes(db))
            {
                foreach (var column in new[] { nameof(IAuditableEntity.CreatedBy), nameof(IAuditableEntity.ModifiedBy) })
                {
                    var sql = $"SELECT COUNT(*) AS \"Value\" FROM \"{type.GetTableName()}\" WHERE \"{type.FindProperty(column)!.GetColumnName()}\" LIKE '%{userId}%'";

                    (await db.Database.SqlQueryRaw<int>(sql).SingleAsync()).Should().Be(0, $"{type.ClrType.Name}.{column} names nobody who has gone");
                }
            }

            return true;
        });

    private sealed class RecordingScrubber : IAuditStampScrubber
    {
        public List<Type> Counted { get; } = [];

        public List<Type> Scrubbed { get; } = [];

        public Task<int> CountAsync<TEntity>(Guid userId, CancellationToken cancellationToken = default)
            where TEntity : class, IAuditableEntity
        {
            // Asked for the preview and again for the erasure's plan.
            if (!Counted.Contains(typeof(TEntity)))
            {
                Counted.Add(typeof(TEntity));
            }

            return Task.FromResult(0);
        }

        public Task<int> ScrubAsync<TEntity>(Guid userId, CancellationToken cancellationToken = default)
            where TEntity : class, IAuditableEntity
        {
            Scrubbed.Add(typeof(TEntity));

            return Task.FromResult(0);
        }
    }

    // ── Seeding ──────────────────────────────────────────────────────────────────────────────

    private sealed record Person(Guid Id, HttpClient Client);

    private sealed record CommunityRef(CommunityId Id, string Slug);

    private sealed record Work(VolunteerOpportunityId Id, Guid Shift);

    private sealed record World(
        Person Member,
        Person Other,
        Person Organiser,
        CommunityId Joined,
        CommunityId Alone,
        CommunityOwnershipTransferId Offer,
        ProgrammeMembershipId PaidMembership,
        VolunteerOpportunityId Promised,
        VolunteerAssignmentId PromisedShift,
        VolunteerAssignmentId WorkedShift,
        VolunteerOpportunityId AskedAbout,
        VolunteerOpportunityId Posted,
        CommunityPollId NamedPoll,
        CommunityPollId AnonymousPoll,
        CommunityPollId AnsweredPoll,
        CommunityPollId UnansweredPoll,
        CommunityPollId InvitedPoll,
        CommunityAnnouncementId Announcement);

    /// <summary>
    /// A member with something in every data set, through the route that writes it where there is one; another
    /// member who shares a community and the polls with them; and the organiser of a body they volunteer for.
    /// </summary>
    private async Task<World> SeedAsync()
    {
        var member = await PersonAsync();
        var other = await PersonAsync();
        var organiser = await PersonAsync();

        // Communities: one of somebody else's, one they only follow, one they founded and nobody joined.
        var joined = await FoundAsync(other, "Privacy joined");
        await JoinAsync(member, joined);
        var followed = await FoundAsync(organiser, "Privacy followed");
        await ReadDataAsync(await member.Client.PostAsJsonAsync($"{Root}/{followed.Slug}/membership", new { action = "follow" }, JsonOptions));
        var alone = await FoundAsync(member, "Privacy alone");
        await ReadDataAsync(await member.Client.PostAsJsonAsync(
            $"{Root}/{alone.Slug}/deletion-request", new { reason = "There is nobody else in it." }, JsonOptions));
        var offer = await OfferAsync(joined, other, member);

        // Programmes: a free membership, and one a payment is bound to.
        var body = await OrganisationAsync(organiser);
        await JoinOrganisationAsync(body, organiser, member, "Organizer");
        await SubscribeAsync(member, organiser, body, paid: false);
        var paidBody = await OrganisationAsync(organiser);
        var paid = await SubscribeAsync(member, organiser, paidBody, paid: true);

        // Volunteering: a shift still to come, one worked and confirmed, one only asked about, one posted.
        var promised = await OpportunityAsync(organiser, body, "Morning stewards");
        var promisedApplication = await ApplyAsync(member, promised);
        await DecideAsync(organiser, promisedApplication, "approve");
        var promisedShift = await AssignAsync(organiser, promisedApplication, promised);

        var workedAt = await OpportunityAsync(organiser, body, "Kitchen");
        var workedApplication = await ApplyAsync(member, workedAt);
        await DecideAsync(organiser, workedApplication, "approve");
        var workedShift = await AssignAsync(organiser, workedApplication, workedAt);
        await ReadDataAsync(await member.Client.PostAsJsonAsync(
            $"{Root}/volunteer/assignments/{workedShift.Value}/check-in", new { }, JsonOptions));
        await ReadDataAsync(await organiser.Client.PostAsJsonAsync(
            $"{Root}/volunteer/assignments/{workedShift.Value}/hours", new { hours = 3.5m }, JsonOptions));

        var askedAbout = await OpportunityAsync(organiser, body, "Evening stewards");
        await ApplyAsync(member, askedAbout);

        var posted = await OpportunityAsync(member, body, "Drivers for the elders' lunch");

        // Polls: somebody else's, named and anonymous; their own, answered by another member and by nobody but
        // themselves; and one they were invited to.
        var named = await PollAsync(organiser, "Move the meeting?");
        await VoteAsync(member, named, "Yes");
        await VoteAsync(other, named, "No");

        var anonymous = await PollAsync(organiser, "Are you happy with the committee?", anonymous: true);
        await VoteAsync(member, anonymous, "No");
        await VoteAsync(other, anonymous, "No");

        var answered = await PollAsync(member, "Shall we hire the hall?");
        await VoteAsync(other, answered, "Yes");

        var unanswered = await PollAsync(member, "Anybody there?");
        await VoteAsync(member, unanswered, "Yes");

        var invited = await PollAsync(organiser, "Who should speak?", invitees: [member.Id, other.Id]);

        var announcement = CommunityAnnouncementId.From((await ReadDataAsync(await member.Client.PostAsJsonAsync($"{Root}/announcements", new
        {
            scope = "Organization",
            scopeId = body,
            title = "Annual general meeting",
            body = "Saturday, in the hall."
        }, JsonOptions))).GetProperty("announcementId").GetGuid());

        await Factory.DrainOutboxAsync();

        return new World(
            member, other, organiser, joined.Id, alone.Id, offer, paid, promised.Id, promisedShift, workedShift,
            askedAbout.Id, posted.Id, named, anonymous, answered, unanswered, invited, announcement);
    }

    private async Task<Person> PersonAsync()
    {
        var (_, auth) = await RegisterVerifiedMemberAsync();

        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.Tokens.AccessToken);

        return new Person(auth.User.Id, client);
    }

    private async Task<CommunityRef> FoundAsync(Person owner, string name)
    {
        var id = CommunityId.From((await ReadDataAsync(await owner.Client.PostAsJsonAsync(Root, new
        {
            name = $"{name} {Guid.NewGuid():N}",
            type = "NationalDiaspora",
            visibility = "Public",
            originCountryCode = "NG"
        }, JsonOptions))).GetProperty("communityId").GetGuid());

        var slug = string.Empty;

        await WithContextAsync(async db =>
        {
            var community = await db.Set<CommunityAggregate>().SingleAsync(row => row.Id == id);
            community.Open().IsSuccess.Should().BeTrue();
            slug = community.Slug.Value;
        });

        return new CommunityRef(id, slug);
    }

    private static async Task JoinAsync(Person person, CommunityRef community) =>
        (await ReadDataAsync(await person.Client.PostAsJsonAsync($"{Root}/{community.Slug}/membership", new { action = "join" }, JsonOptions)))
            .GetProperty("state").GetString().Should().Be("Member");

    /// <summary>The owner asks the member to take the community over. They have to help run it first.</summary>
    private async Task<CommunityOwnershipTransferId> OfferAsync(CommunityRef community, Person owner, Person member)
    {
        (await member.Client.PutAsJsonAsync($"{Root}/{community.Slug}/membership/visibility", new { visibility = "CommunityOnly" }, JsonOptions))
            .EnsureSuccessStatusCode();

        var id = CommunityOwnershipTransferId.New();

        await WithContextAsync(async db =>
        {
            var membership = await db.Set<CommunityMembership>()
                .SingleAsync(row => row.CommunityId == community.Id && row.MemberId == UserId.From(member.Id));
            membership.Grant(CommunityMembershipRole.Administrator).IsSuccess.Should().BeTrue();

            db.Set<CommunityOwnershipTransfer>().Add(CommunityOwnershipTransfer.Offer(
                id,
                await db.Set<CommunityAggregate>().SingleAsync(row => row.Id == community.Id),
                UserId.From(owner.Id),
                UserId.From(member.Id),
                "Would you take it on?",
                DateTimeOffset.UtcNow,
                expiryDays: 14).Value);
        });

        return id;
    }

    private static async Task<Guid> OrganisationAsync(Person owner)
    {
        var id = (await ReadDataAsync(await owner.Client.PostAsJsonAsync($"{CommunityLife}/organizations", new
        {
            name = $"Privacy Volunteers {Guid.NewGuid():N}",
            summary = "A body for the privacy suite.",
            organizationTypeKey = "cultural-association",
            countryCode = "GB",
            cityName = "London"
        }, JsonOptions))).GetProperty("organizationId").GetGuid();

        await ReadDataAsync(await owner.Client.PostAsJsonAsync($"{CommunityLife}/organizations/{id}/publish", new { }, JsonOptions));

        return id;
    }

    private static async Task<Guid> JoinOrganisationAsync(Guid organisation, Person owner, Person invited, string role)
    {
        var membership = (await ReadDataAsync(await owner.Client.PostAsJsonAsync(
            $"{CommunityLife}/organizations/{organisation}/members/invitations", new { memberUserId = invited.Id, role }, JsonOptions)))
            .GetProperty("membershipId").GetGuid();

        await ReadDataAsync(await invited.Client.PostAsJsonAsync(
            $"{CommunityLife}/organizations/{organisation}/members/{membership}/decision", new { approve = true }, JsonOptions));

        return membership;
    }

    private async Task<ProgrammeMembershipId> SubscribeAsync(Person member, Person owner, Guid organisation, bool paid)
    {
        var programme = await ReadDataAsync(await owner.Client.PutAsJsonAsync($"{Root}/{organisation}/membership", new
        {
            summary = "Join us.",
            visibility = "Public",
            isOpen = true,
            requiresApproval = false,
            tiers = new object[]
            {
                paid
                    ? new { name = "Patron", description = "The paid one.", priceAmount = 25m, currency = "GBP", billingPeriod = "Yearly", sortOrder = 0 }
                    : new { name = "Supporter", description = "The free one.", billingPeriod = "Yearly", sortOrder = 0 }
            }
        }, JsonOptions));

        var tier = programme.GetProperty("tiers")[0].GetProperty("tierId").GetGuid();

        var id = ProgrammeMembershipId.From((await ReadDataAsync(await member.Client.PostAsJsonAsync(
            $"{Root}/{organisation}/memberships/applications", new { tierId = tier }, JsonOptions))).GetProperty("membershipId").GetGuid());

        if (paid)
        {
            // The payment settled, as Financial would tell this module once it had.
            await WithContextAsync(async db =>
            {
                var membership = await db.Set<ProgrammeMembership>().SingleAsync(row => row.Id == id);
                membership.MoveTo(
                        ProgrammeMembershipStatus.Active, Guid.NewGuid(), DateTimeOffset.UtcNow, MembershipActor.System, renewalMonths: 12)
                    .IsSuccess.Should().BeTrue();
                membership.AttachPayment(Guid.NewGuid(), DateTimeOffset.UtcNow);
            });
        }

        return id;
    }

    private static async Task<Work> OpportunityAsync(Person organiser, Guid organisation, string title, bool publish = true)
    {
        var start = DateTimeOffset.UtcNow.AddDays(14);

        var created = await ReadDataAsync(await organiser.Client.PostAsJsonAsync($"{Root}/volunteer/opportunities", new
        {
            organizationId = organisation,
            title,
            description = "Help us run it.",
            cause = "Food poverty",
            countryCode = "GB",
            cityName = "London",
            startsAt = start,
            endsAt = start.AddHours(4),
            capacity = 2,
            shifts = new[] { new { label = "Morning", startsAt = start, endsAt = start.AddHours(4), capacity = 2 } },
            publish,
            idempotencyKey = Guid.NewGuid().ToString("N")
        }, JsonOptions));

        return new Work(
            VolunteerOpportunityId.From(created.GetProperty("opportunityId").GetGuid()),
            created.GetProperty("shifts")[0].GetProperty("shiftId").GetGuid());
    }

    private static async Task<VolunteerApplicationId> ApplyAsync(Person volunteer, Work work) =>
        VolunteerApplicationId.From((await ReadDataAsync(await volunteer.Client.PostAsJsonAsync(
            $"{Root}/volunteer/opportunities/{work.Id.Value}/applications",
            new
            {
                shiftId = work.Shift,
                answers = new Dictionary<string, string> { ["Why?"] = "I want to help." },
                idempotencyKey = Guid.NewGuid().ToString("N")
            },
            JsonOptions))).GetProperty("applicationId").GetGuid());

    private static async Task DecideAsync(Person organiser, VolunteerApplicationId application, string decision) =>
        await ReadDataAsync(await organiser.Client.PostAsJsonAsync(
            $"{Root}/volunteer/applications/{application.Value}/decision", new { decision }, JsonOptions));

    private static async Task<VolunteerAssignmentId> AssignAsync(Person organiser, VolunteerApplicationId application, Work work) =>
        VolunteerAssignmentId.From((await ReadDataAsync(await organiser.Client.PostAsJsonAsync(
            $"{Root}/volunteer/assignments", new { applicationId = application.Value, shiftId = work.Shift }, JsonOptions)))
            .GetProperty("assignmentId").GetGuid());

    private static async Task<CommunityPollId> PollAsync(
        Person creator, string question, bool anonymous = false, Guid[]? invitees = null) =>
        CommunityPollId.From((await ReadDataAsync(await creator.Client.PostAsJsonAsync($"{Root}/polls", new
        {
            question,
            votingType = "SingleChoice",
            audience = invitees is null ? "Public" : "Invited",
            inviteeUserIds = invitees,
            options = new[] { new { label = "Yes" }, new { label = "No" } },
            isAnonymous = anonymous,
            showResultsBeforeClose = true,
            publish = true
        }, JsonOptions))).GetProperty("pollId").GetGuid());

    private async Task VoteAsync(Person voter, CommunityPollId poll, string label)
    {
        var option = (await PollAsync(poll))!.Options.Single(candidate => candidate.Label == label).Id.Value;

        await ReadDataAsync(await voter.Client.PostAsJsonAsync(
            $"{Root}/polls/{poll.Value}/responses",
            new { selectedOptionIds = new[] { option }, idempotencyKey = Guid.NewGuid().ToString("N") },
            JsonOptions));
    }

    private async Task WithContextAsync(Func<DiasporaDbContext, Task> change)
    {
        using var scope = Factory.Services.CreateScope();

        await change(scope.ServiceProvider.GetRequiredService<DiasporaDbContext>());
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
    }

    private static async Task<JsonElement> ReadDataAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.IsSuccessStatusCode.Should().BeTrue($"the request should succeed, got {(int)response.StatusCode}: {body}");

        using var document = JsonDocument.Parse(body);

        return document.RootElement.GetProperty("data").Clone();
    }
}
