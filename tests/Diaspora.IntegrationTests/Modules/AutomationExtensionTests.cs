using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.Contracts.Automation.V1.Extensibility;
using Diaspora.Contracts.CommunityLife.V1.Events;
using Diaspora.Contracts.Conversations.V1.Events;
using Diaspora.Contracts.Events;
using Diaspora.Contracts.Housing.V1.Events;
using Diaspora.Contracts.Jobs.V1.Events;
using Diaspora.Contracts.Marketplace.V1.Events;
using Diaspora.Infrastructure.Services;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Automation.Domain.Catalog;
using Diaspora.Modules.Automation.Domain.Enums;
using Diaspora.Modules.Automation.Domain.Repositories;
using Diaspora.Modules.Automation.Domain.Scheduling;
using Diaspora.Modules.CommunityProgramme.Extensibility.Automation;
using Diaspora.Platform.Messaging;
using FluentAssertions;
using FluentAssertions.Execution;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

// Housing publishes a contract with this name as well.
using MarketplaceReservationCancelled = Diaspora.Contracts.Marketplace.V1.Events.ReservationCancelledIntegrationEvent;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// B23.x Wave 12 — the triggers, conditions and actions the foundation left open.
///
/// <para><b>Every trigger here is driven by a real published contract through the real outbox.</b>
/// Nothing writes a run, a horizon row or a resolved condition value directly: a suite that did would
/// be asserting its own fixture reads back, which is what Wave 4's severest finding was and what the
/// B23 suite's own header records.</para>
///
/// <para><b>Both sides of every predicate.</b> A price edit that moved the price and one that did
/// not; an enquiry from a stranger and one the member sent themselves; a horizon that is armed and
/// one that is cancelled. A query asserted only against zero rows is unproved.</para>
/// </summary>
[Collection(SignalsCollection.Name)]
public sealed class AutomationExtensionTests : PooledIdentityTestBase
{
    private const string Automations = "/api/v1/automations";

    /// <summary>Who holds the events here.</summary>
    private static readonly Guid Organiser = Guid.NewGuid();

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public AutomationExtensionTests(CustomWebApplicationFactory factory) : base(factory) { }

    // ════════════════════════════════════════════════════════════════════════════════════════
    // W12-GAP-001 — savedSearch.priceChanged, over the contract Wave 11 said did not exist.
    // ════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// A listing whose price moved runs the rule; one whose caption moved does not.
    /// <para>
    /// The second half is the whole reason the publishing contract carries a changed-field list. A
    /// consumer that could only see "something changed" would notify on every typo, and a member
    /// watching a price would learn to ignore it.
    /// </para>
    /// </summary>
    [Fact]
    public async Task A_price_that_moved_runs_the_rule_and_a_caption_edit_does_not()
    {
        await NewVerifiedMemberAsync();

        // 21 Oct 2026: a price change reaches only the members whose saved search the listing
        // matches, and only for a listing a stranger could find. Both are set up here so this test
        // keeps proving what it was written for — the changed-field guard.
        var category = $"price-watch-{Guid.NewGuid():N}";
        await SaveSearchAsync("marketplace", new { category });

        var automation = await CreateAutomationAsync(
            "Tell me when the price drops",
            trigger: "savedSearch.priceChanged",
            activate: true);

        // The negative half first, so a rule that fires on everything cannot pass by accident.
        await PublishAsync(new ListingUpdatedIntegrationEvent
        {
            ListingId = Guid.NewGuid(),
            SellerId = Guid.NewGuid(),
            ChangedFields = ["title", "description"],
            ChangedAt = DateTimeOffset.UtcNow,
            IsListedPublicly = true,
            IsPriceDisclosed = true,
            CategoryKey = category
        });

        await Factory.DrainOutboxAsync();

        var afterCaption = await RunsForAsync(automation.Id);
        afterCaption.Items.Should().BeEmpty("a caption edit is not a price change");

        await PublishAsync(new ListingUpdatedIntegrationEvent
        {
            ListingId = Guid.NewGuid(),
            SellerId = Guid.NewGuid(),
            ChangedFields = ["price"],
            PriceAmount = 420m,
            PreviousPriceAmount = 500m,
            CurrencyCode = "GBP",
            ChangedAt = DateTimeOffset.UtcNow,
            IsListedPublicly = true,
            IsPriceDisclosed = true,
            CategoryKey = category
        });

        await Factory.DrainOutboxAsync();

        var afterPrice = await RunsForAsync(automation.Id);
        var run = afterPrice.Items.Should().ContainSingle().Subject;

        run.TriggerSummary.Should().Contain("dropped", "the payload said what direction it moved");
        run.ActionOutcomes.Should().ContainSingle();
    }

    /// <summary>
    /// The housing half of the same trigger, over Wave 12's own contract.
    /// <para>
    /// <b>An undisclosed rent produces nothing</b>, which is the guard that keeps the platform from
    /// reporting a number the landlord chose not to publish.
    /// </para>
    /// </summary>
    [Fact]
    public async Task A_rent_that_moved_runs_the_rule_only_when_the_landlord_disclosed_it()
    {
        await NewVerifiedMemberAsync();

        var accommodationType = $"rent-watch-{Guid.NewGuid():N}";
        await SaveSearchAsync("housing", new { accommodationType });

        var automation = await CreateAutomationAsync(
            "Tell me when the rent drops",
            trigger: "savedSearch.priceChanged",
            activate: true);

        await PublishAsync(new HousingUpdatedIntegrationEvent
        {
            ListingId = Guid.NewGuid(),
            LandlordId = Guid.NewGuid(),
            ChangedFields = ["Price"],
            IsRentDisclosed = false,
            RentAmount = null,
            ChangedAt = DateTimeOffset.UtcNow,
            IsListedPublicly = true,
            AccommodationTypeKey = accommodationType
        });

        await Factory.DrainOutboxAsync();
        (await RunsForAsync(automation.Id)).Items
            .Should().BeEmpty("an undisclosed rent is not a figure the platform may report");

        await PublishAsync(new HousingUpdatedIntegrationEvent
        {
            ListingId = Guid.NewGuid(),
            LandlordId = Guid.NewGuid(),
            ChangedFields = ["Price"],
            IsRentDisclosed = true,
            RentAmount = 1_200m,
            CurrencyCode = "GBP",
            CountryCode = "GB",
            ChangedAt = DateTimeOffset.UtcNow,
            IsListedPublicly = true,
            AccommodationTypeKey = accommodationType
        });

        await Factory.DrainOutboxAsync();
        (await RunsForAsync(automation.Id)).Items.Should().ContainSingle();
    }

    // ════════════════════════════════════════════════════════════════════════════════════════
    // W12-GAP-006 · 007 · 008 — the three enquiry triggers, over one Conversations contract.
    // ════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// A buyer's enquiry runs the seller's rule and never the buyer's.
    /// <para>
    /// The second half is the property that makes the trigger usable at all: the initiator's own
    /// automation must not fire on their own message, or a member who wrote "tell me when I get an
    /// enquiry" would be told about every enquiry they sent.
    /// </para>
    /// </summary>
    [Fact]
    public async Task An_enquiry_runs_the_recipients_rule_and_never_the_senders()
    {
        var (seller, sellerToken) = await NewMemberAsync();

        var sellerRule = await CreateAutomationAsync(
            "Tell me about enquiries",
            trigger: "listing.inquiryReceived",
            ownerKind: "seller",
            activate: true);

        var (buyer, buyerToken) = await NewMemberAsync();

        var buyerRule = await CreateAutomationAsync(
            "Tell me about enquiries too",
            trigger: "listing.inquiryReceived",
            ownerKind: "seller",
            activate: true);

        await PublishAsync(new ConversationCreatedIntegrationEvent
        {
            ConversationId = Guid.NewGuid(),
            ContextType = "MarketplaceListing",
            EntityId = Guid.NewGuid().ToString("D"),
            InitiatorUserId = buyer,
            ParticipantUserIds = [buyer, seller],
            Status = "Active",
            CreatedAt = DateTimeOffset.UtcNow
        });

        await Factory.DrainOutboxAsync();

        // History is owner-filtered, so each rule is read as the member who owns it. Reading both as
        // one caller would prove the filter rather than the trigger.
        Api.Authenticate(sellerToken);
        var sellerRuns = await RunsForAsync(sellerRule.Id);
        sellerRuns.Items.Should().ContainSingle("the seller received the enquiry");

        sellerRuns.Items[0].TriggerSummary.Should().NotContain(
            buyer.ToString(), "who it is from stays in the member's inbox");

        Api.Authenticate(buyerToken);
        var buyerRuns = await RunsForAsync(buyerRule.Id);
        buyerRuns.Items.Should().BeEmpty("the buyer sent it; it is not an enquiry they received");
    }

    /// <summary>
    /// A pending message request produces nothing.
    /// <para>
    /// Firing on one would route an automation around the acceptance gate the context type exists to
    /// impose.
    /// </para>
    /// </summary>
    [Fact]
    public async Task A_conversation_still_awaiting_acceptance_produces_no_enquiry_run()
    {
        var landlord = await NewVerifiedMemberAsync();

        var automation = await CreateAutomationAsync(
            "Tell me about enquiries",
            trigger: "housing.inquiryReceived",
            ownerKind: "landlord",
            activate: true);

        await PublishAsync(new ConversationCreatedIntegrationEvent
        {
            ConversationId = Guid.NewGuid(),
            ContextType = "HousingListing",
            EntityId = Guid.NewGuid().ToString("D"),
            InitiatorUserId = Guid.NewGuid(),
            ParticipantUserIds = [Guid.NewGuid(), landlord],
            Status = "PendingRequest",
            CreatedAt = DateTimeOffset.UtcNow
        });

        await Factory.DrainOutboxAsync();

        (await RunsForAsync(automation.Id)).Items.Should().BeEmpty(
            "a request nobody has accepted is not yet a conversation");
    }

    // ════════════════════════════════════════════════════════════════════════════════════════
    // W12-GAP-002 · 003 · 004 · 005 — the dated-subject store.
    // ════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// A publication with a closing date is remembered, and a republication does not remember it twice.
    /// <para>
    /// The uniqueness is a database constraint on <c>(TriggerKey, SubjectId)</c> rather than a read,
    /// because two instances consuming a redelivered message would both pass a read.
    /// </para>
    /// </summary>
    [Fact]
    public async Task A_closing_date_is_remembered_once_however_many_times_it_is_published()
    {
        await NewVerifiedMemberAsync();

        var jobId = Guid.NewGuid();
        var closingAt = DateTimeOffset.UtcNow.AddDays(30);

        // Two publications naming one subject — a republished posting, which is what an employer
        // correcting a typo produces and what a redelivery looks like to the horizon store. Sending
        // one instance twice is not the test: an outbox row carries its own identity.
        await PublishAsync(JobPublication(jobId, closingAt));
        await PublishAsync(JobPublication(jobId, closingAt));
        await Factory.DrainOutboxAsync();

        using var scope = Factory.Services.CreateScope();
        var horizons = scope.ServiceProvider.GetRequiredService<IAutomationSubjectHorizonRepository>();

        var found = await horizons.FindAsync("job.closingSoon", jobId);

        found.Should().NotBeNull("a published closing date is a moment to come back to");
        found!.SubjectKind.Should().Be(AutomationSubjectKinds.Job);
        found.DueAt.Should().BeBefore(closingAt, "the platform comes back before the date, not on it");

        var everything = await horizons.ListForSubjectAsync(jobId);
        everything.Should().ContainSingle("a republication must not arm a second horizon");
    }

    /// <summary>
    /// The reminder reaches whoever watches for closing jobs, so it waits until anybody could find this one, and
    /// goes when nobody can any more.
    /// </summary>
    [Fact]
    public async Task A_closing_date_is_remembered_only_while_people_can_find_the_job()
    {
        var jobId = Guid.NewGuid();
        var closingAt = DateTimeOffset.UtcNow.AddDays(30);

        await PublishAsync(JobPublication(jobId, closingAt) with { IsListedPublicly = false });
        await Factory.DrainOutboxAsync();

        (await RememberedAsync(jobId)).Should().BeEmpty("it was published for people with the link");

        await PublishAsync(JobPublication(jobId, closingAt) with
        {
            IsFirstPublication = false,
            IsListedPublicly = true
        });
        await Factory.DrainOutboxAsync();

        (await RememberedAsync(jobId)).Should().ContainSingle("it was opened to everybody");

        await PublishAsync(Edited(jobId, isListedPublicly: true));
        await Factory.DrainOutboxAsync();

        (await RememberedAsync(jobId)).Should().ContainSingle("an edit leaves it where people find it");

        await PublishAsync(Edited(jobId, isListedPublicly: false));
        await Factory.DrainOutboxAsync();

        (await RememberedAsync(jobId)).Should().BeEmpty("it was hidden");
    }

    private static JobUpdatedIntegrationEvent Edited(Guid jobId, bool isListedPublicly) => new()
    {
        JobId = jobId,
        EmployerId = Guid.NewGuid(),
        ChangedFields = ["description"],
        ChangedAt = DateTimeOffset.UtcNow,
        IsListedPublicly = isListedPublicly
    };

    /// <summary>
    /// A posting that closed early cancels the horizon rather than leaving it to fire.
    /// <para>
    /// The cancellation half of every horizon. Without it the platform reminds a member about
    /// something that is no longer going to happen, which is worse than not reminding them at all.
    /// </para>
    /// </summary>
    [Fact]
    public async Task A_subject_that_goes_away_cancels_its_horizon()
    {
        await NewVerifiedMemberAsync();

        var jobId = Guid.NewGuid();

        await PublishAsync(JobPublication(jobId, DateTimeOffset.UtcNow.AddDays(30)));
        await Factory.DrainOutboxAsync();

        using (var armed = Factory.Services.CreateScope())
        {
            var horizons = armed.ServiceProvider
                .GetRequiredService<IAutomationSubjectHorizonRepository>();

            (await horizons.ListForSubjectAsync(jobId)).Should().ContainSingle(
                "the horizon is armed before the posting closes");
        }

        await DeliverAsync(Closed(jobId));

        using var scope = Factory.Services.CreateScope();
        var repository = scope.ServiceProvider
            .GetRequiredService<IAutomationSubjectHorizonRepository>();

        (await repository.ListForSubjectAsync(jobId)).Should().BeEmpty(
            "a closed posting has nothing left to warn about");
    }

    /// <summary>
    /// A closing date already inside the notice period arms nothing.
    /// <para>
    /// The frontend's wording for all four horizon triggers is "a set time before". Firing now would
    /// tell somebody a job closes "soon" when it closes in an hour, or has already closed.
    /// </para>
    /// </summary>
    [Fact]
    public async Task A_date_inside_the_notice_period_arms_nothing()
    {
        await NewVerifiedMemberAsync();

        var jobId = Guid.NewGuid();

        await PublishAsync(JobPublication(jobId, DateTimeOffset.UtcNow.AddHours(2)));
        await Factory.DrainOutboxAsync();

        using var scope = Factory.Services.CreateScope();
        var horizons = scope.ServiceProvider
            .GetRequiredService<IAutomationSubjectHorizonRepository>();

        (await horizons.ListForSubjectAsync(jobId)).Should().BeEmpty(
            "there is no longer time to give the member the notice the trigger promises");
    }

    /// <summary>
    /// A viewing appointment is remembered against the seeker, and the landlord is not named.
    /// <para>
    /// The frontend scopes <c>housing.viewingReminder</c> to <c>user</c> and describes it as "I have
    /// a viewing coming up". The landlord arranged it; reminding them of their own diary is a
    /// different feature nobody asked for.
    /// </para>
    /// </summary>
    [Fact]
    public async Task A_viewing_is_remembered_against_the_seeker_alone()
    {
        var seeker = await NewVerifiedMemberAsync();

        var viewingId = Guid.NewGuid();
        var landlordId = Guid.NewGuid();

        await PublishAsync(new ViewingScheduledIntegrationEvent
        {
            ViewingId = viewingId,
            ListingId = Guid.NewGuid(),
            LandlordId = landlordId,
            SeekerUserId = seeker,
            ScheduledFor = DateTimeOffset.UtcNow.AddDays(5),
            DurationMinutes = 30,
            IsVirtual = false,
            ScheduledAt = DateTimeOffset.UtcNow
        });

        await Factory.DrainOutboxAsync();

        using var scope = Factory.Services.CreateScope();
        var horizons = scope.ServiceProvider
            .GetRequiredService<IAutomationSubjectHorizonRepository>();

        var horizon = (await horizons.ListForSubjectAsync(viewingId)).Should().ContainSingle().Subject;

        horizon.TriggerKey.Should().Be("housing.viewingReminder");
        horizon.Owners().Should().ContainSingle().Which.Should().Be(seeker);
        horizon.Owners().Should().NotContain(landlordId, "the landlord arranged it");
    }

    // ════════════════════════════════════════════════════════════════════════════════════════
    // A date that moves, and a thing that goes away — 24 Dec 2026.
    // ════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// While anybody can find an event its reminder is for everybody who watches for one, and otherwise for the
    /// people who hold it. Which of the two it is can change after the reminder was set.
    /// </summary>
    [Fact]
    public async Task The_reminder_of_an_event_is_for_the_people_who_can_find_it_now()
    {
        var (eventId, startsAt) = (Guid.NewGuid(), Midnight(inDays: 30));

        await DeliverAsync(EventPublication(eventId, startsAt));
        (await RememberedAsync(eventId)).Should().ContainSingle().Which.Owners().Should().BeEmpty();

        await DeliverAsync(EventEdit(eventId, startsAt) with
        {
            ChangedFields = ["Visibility"],
            IsMaterialChange = false,
            IsListedPublicly = false
        });
        (await RememberedAsync(eventId)).Should().ContainSingle().Which.Owners().Should().Equal(Organiser);

        await DeliverAsync(EventEdit(eventId, startsAt));
        (await RememberedAsync(eventId)).Should().ContainSingle().Which.Owners().Should().BeEmpty();
    }

    /// <summary>
    /// An event that is brought forward too far to remind anybody in time is remembered again when it is put off,
    /// unless it was called off in between. So is a reminder that somebody set for themself, an hour before.
    /// </summary>
    [Theory]
    [InlineData(120, false)]
    [InlineData(30, false)]
    [InlineData(-60, false)]
    [InlineData(120, true)]
    [InlineData(30, true)]
    public async Task An_event_that_is_put_off_is_remembered_unless_it_was_called_off(
        int minutesAway, bool isCalledOff)
    {
        await NewVerifiedMemberAsync();
        var (eventId, startsAt) = (Guid.NewGuid(), Midnight(inDays: 30));

        await DeliverAsync(EventPublication(eventId, startsAt));
        await RemindMeAsync("event", eventId, startsAt);
        await DeliverAsync(EventEdit(eventId, DateTimeOffset.UtcNow.AddMinutes(minutesAway)));

        if (isCalledOff)
        {
            await DeliverAsync(EventCancellation(eventId));
        }

        await DeliverAsync(EventEdit(eventId, startsAt.AddDays(1)));

        (await RememberedAsync(eventId)).Should().HaveCount(isCalledOff ? 0 : 1);
        (await RemindersAsync("event", eventId)).Should().ContainSingle()
            .Which.State.Should().Be(isCalledOff ? "cancelled" : "scheduled");
    }

    /// <summary>
    /// Somebody has one reminder of each kind for a thing. When it was sent and the thing is put off, that one is
    /// set again.
    /// </summary>
    [Fact]
    public async Task A_rule_sets_a_reminder_again_when_it_was_sent_and_the_date_moves()
    {
        await NewVerifiedMemberAsync();
        var rule = await CreateAutomationAsync(
            "Remind me of whatever moves", trigger: "event.updated", action: "reminder.schedule", activate: true);
        var (eventId, startsAt) = (Guid.NewGuid(), Midnight(inDays: 10));

        await DeliverAsync(EventEdit(eventId, startsAt));
        var first = (await RemindersAsync("event", eventId)).Should().ContainSingle().Subject;
        first.ScheduledFor.Should().Be(startsAt.AddHours(-1));
        await MarkSentAsync(eventId);

        await DeliverAsync(EventEdit(eventId, startsAt.AddDays(20)));

        (await RemindersAsync("event", eventId)).Should().Equal(
            first with { ScheduledFor = startsAt.AddDays(20).AddHours(-1) });
        (await RunsForAsync(rule.Id)).Items.Should().HaveCount(2);
    }

    /// <summary>Somebody has one reminder of each kind for a thing, as when they set it by hand.</summary>
    [Theory]
    [InlineData("start", "start", 0)]
    [InlineData("END", "end", 3)]
    [InlineData("doors", "start", 0)]
    public async Task A_rule_sets_one_reminder_of_each_kind(string asked, string anchor, int hoursAfterStart)
    {
        await NewVerifiedMemberAsync();
        var step = new
        {
            key = "reminder.schedule",
            parameters = JsonSerializer.Serialize(new { offsetMinutes = 60, anchor = asked }, JsonOptions)
        };
        var rule = await CreateAutomationAsync(
            "Remind me of whatever moves", trigger: "event.updated", steps: [step, step], activate: true);
        var (eventId, startsAt) = (Guid.NewGuid(), Midnight(inDays: 10));

        await DeliverAsync(EventEdit(eventId, startsAt));

        (await RemindersAsync("event", eventId)).Should().ContainSingle().Which.Should().BeEquivalentTo(
            new { State = "scheduled", Anchor = anchor, ScheduledFor = startsAt.AddHours(hoursAfterStart - 1) });
        (await RunsForAsync(rule.Id)).Items.Should().ContainSingle()
            .Which.ActionOutcomes.Select(outcome => outcome.Status)
            .Should().BeEquivalentTo("succeeded", "suppressed");
    }

    /// <summary>
    /// A reminder that somebody set for themself goes as long before the new date as it went before the old one.
    /// What is moved while nobody can find it says so when it is shown again.
    /// </summary>
    [Theory]
    [InlineData("job", "is moved")]
    [InlineData("job", "is shown again")]
    [InlineData("event", "is moved")]
    [InlineData("event", "is one of a series and moved alone")]
    [InlineData("event", "is shown again")]
    [InlineData("listing", "is renewed")]
    public async Task A_members_own_reminder_goes_by_the_date_that_a_thing_has_now(string kind, string how)
    {
        await NewVerifiedMemberAsync();
        var (id, date) = (Guid.NewGuid(), Midnight(inDays: 10));
        await RemindMeAsync(kind, id, date);

        await DeliverAsync((kind, how) switch
        {
            ("job", "is moved") => JobEdit(id, date.AddDays(5)),
            ("event", "is moved") => EventEdit(id, date.AddDays(5)),
            ("event", "is one of a series and moved alone") => MovedAlone(id, date, date.AddDays(5)),
            _ => Publication(kind, id, date.AddDays(5), isFirst: false)
        });

        (await RemindersAsync(kind, id)).Should().ContainSingle().Which.Should().BeEquivalentTo(
            new { State = "scheduled", ScheduledFor = date.AddDays(5).AddHours(-1) });
    }

    /// <summary>Somebody can ask to be told before an event ends. That one goes by the end.</summary>
    [Theory]
    [InlineData("is moved")]
    [InlineData("is one of a series and moved alone")]
    [InlineData("is shown again")]
    public async Task A_reminder_of_the_end_of_an_event_goes_by_the_end(string how)
    {
        await NewVerifiedMemberAsync();
        var (id, date) = (Guid.NewGuid(), Midnight(inDays: 10));
        await RemindMeAsync("event", id, date.AddHours(3), anchor: "end");

        await DeliverAsync(how switch
        {
            "is moved" => EventEdit(id, date.AddDays(5)),
            "is shown again" => Publication("event", id, date.AddDays(5), isFirst: false),
            _ => MovedAlone(id, date, date.AddDays(5))
        });

        (await RemindersAsync("event", id)).Should().ContainSingle()
            .Which.ScheduledFor.Should().Be(date.AddDays(5).AddHours(2));
    }

    /// <summary>It is cancelled and not sent, and they can see that.</summary>
    [Theory]
    [InlineData("job", "closes")]
    [InlineData("job", "is removed")]
    [InlineData("job", "does not close any more")]
    [InlineData("job", "is shown again and does not close any more")]
    [InlineData("job", "is brought forward")]
    [InlineData("event", "is called off")]
    [InlineData("event", "is filed away")]
    [InlineData("event", "is deleted")]
    [InlineData("event", "is taken back to a draft")]
    [InlineData("event", "is brought forward")]
    [InlineData("viewing", "is called off")]
    [InlineData("viewing", "is over")]
    [InlineData("reservation", "is called off")]
    [InlineData("listing", "is filed away")]
    [InlineData("listing", "is removed")]
    [InlineData("listing", "is sold out")]
    [InlineData("listing", "is renewed for too short a time")]
    public async Task A_members_own_reminder_goes_when_there_is_nothing_left_to_remind_them_of(string kind, string how)
    {
        await NewVerifiedMemberAsync();
        var (id, soon) = (Guid.NewGuid(), DateTimeOffset.UtcNow.AddMinutes(30));
        await RemindMeAsync(kind, id, Midnight(inDays: 10));

        await DeliverAsync((kind, how) switch
        {
            ("job", "is shown again and does not close any more") =>
                JobPublication(id, soon) with { IsFirstPublication = false, ClosingAt = null },
            ("job", "is brought forward") => JobEdit(id, soon),
            ("event", "is brought forward") => EventEdit(id, soon),
            ("listing", "is renewed for too short a time") => Publication(kind, id, soon, isFirst: false),
            _ => Gone(kind, how, id)
        });

        (await RemindersAsync(kind, id)).Should().ContainSingle().Which.State.Should().Be("cancelled");
    }

    /// <summary>Staff may show it again, and nobody has to set their reminder anew for that.</summary>
    [Theory]
    [InlineData("is hidden")]
    [InlineData("is suspended")]
    public async Task A_members_own_reminder_stays_while_staff_look_at_an_event(string how)
    {
        await NewVerifiedMemberAsync();
        var (id, date) = (Guid.NewGuid(), Midnight(inDays: 10));
        await RemindMeAsync("event", id, date);

        await DeliverAsync(Gone("event", how, id));

        (await RemindersAsync("event", id)).Should().ContainSingle().Which.Should().BeEquivalentTo(
            new { State = "scheduled", ScheduledFor = date.AddHours(-1) });
    }

    /// <summary>One of several is sold. The reservation is over, and the listing is still there.</summary>
    [Fact]
    public async Task A_sale_of_one_of_several_ends_only_what_is_about_the_reservation()
    {
        await NewVerifiedMemberAsync();
        var (listing, reservation, date) = (Guid.NewGuid(), Guid.NewGuid(), Midnight(inDays: 10));
        await DeliverAsync(Publication("listing", listing, date, isFirst: true));
        await RemindMeAsync("listing", listing, date);
        await RemindMeAsync("reservation", reservation, date);

        await DeliverAsync(Sale(listing, isSoldOut: false, reservation));

        (await RememberedAsync(listing)).Should().ContainSingle();
        (await RemindersAsync("listing", listing)).Should().ContainSingle().Which.State.Should().Be("scheduled");
        (await RemindersAsync("reservation", reservation)).Should().ContainSingle()
            .Which.State.Should().Be("cancelled");
    }

    /// <summary>
    /// A rule can remind a seller of an offer before it runs out. An offer has a date of its own, so the reminder
    /// stays where it is when the listing is renewed. A sale ends the offers, so it does not come back with the
    /// listing.
    /// </summary>
    [Fact]
    public async Task The_reminder_of_an_offer_goes_by_the_date_of_the_offer()
    {
        var seller = await NewVerifiedMemberAsync();
        await CreateAutomationAsync(
            "Remind me of offers",
            trigger: "listing.offerReceived",
            action: "reminder.schedule",
            ownerKind: "seller",
            activate: true);
        var (listing, runsOut) = (Guid.NewGuid(), Midnight(inDays: 3));

        await DeliverAsync(Offer(listing, seller, runsOut));
        await DeliverAsync(Publication("listing", listing, Midnight(inDays: 40), isFirst: false));
        (await PendingAsync(listing)).Should().ContainSingle()
            .Which.ScheduledFor.Should().Be(runsOut.AddHours(-1));

        await DeliverAsync(Gone("listing", "is sold out", listing));
        (await PendingAsync(listing)).Should().BeEmpty();

        await DeliverAsync(Publication("listing", listing, Midnight(inDays: 50), isFirst: false));
        (await PendingAsync(listing)).Should().BeEmpty();
    }

    /// <summary>
    /// What comes back is remembered for the date that it has then, by the platform and for whoever set a reminder.
    /// It is remembered once, also when a message arrives twice.
    /// </summary>
    [Theory]
    [InlineData("job", "is hidden")]
    [InlineData("job", "closes")]
    [InlineData("job", "is removed")]
    [InlineData("job", "does not close any more")]
    [InlineData("event", "is hidden")]
    [InlineData("event", "is called off")]
    [InlineData("event", "is filed away")]
    [InlineData("event", "is taken back to a draft")]
    [InlineData("listing", "is filed away")]
    [InlineData("listing", "is removed")]
    [InlineData("listing", "is sold out")]
    public async Task What_comes_back_is_remembered_for_the_date_that_it_has_then(string kind, string how)
    {
        await NewVerifiedMemberAsync();
        var (id, date) = (Guid.NewGuid(), Midnight(inDays: 10));
        await DeliverAsync(Publication(kind, id, date, isFirst: true));
        await RemindMeAsync(kind, id, date);

        await DeliverTwiceAsync(Gone(kind, how, id));
        (await RememberedAsync(id)).Should().BeEmpty();

        await DeliverTwiceAsync(how == "does not close any more"
            ? JobEdit(id, date.AddDays(5))
            : Publication(kind, id, date.AddDays(5), isFirst: false));

        (await RememberedAsync(id)).Should().ContainSingle()
            .Which.SubjectMoment.Should().Be(date.AddDays(5));
        (await RemindersAsync(kind, id)).Should().ContainSingle().Which.Should().BeEquivalentTo(
            new { State = "scheduled", ScheduledFor = date.AddDays(5).AddHours(-1) });
    }

    /// <summary>What went out is not said a second time when the thing goes away and comes back.</summary>
    [Theory]
    [InlineData("job", "closes")]
    [InlineData("event", "is filed away")]
    [InlineData("listing", "is filed away")]
    public async Task Nobody_is_reminded_twice_of_what_goes_away_and_comes_back(string kind, string how)
    {
        await NewVerifiedMemberAsync();
        var (id, date) = (Guid.NewGuid(), Midnight(inDays: 10));
        await DeliverAsync(Publication(kind, id, date, isFirst: true));
        await RemindMeAsync(kind, id, date);
        await EverythingWentOutAsync(id);

        await DeliverAsync(Gone(kind, how, id));
        await DeliverAsync(Publication(kind, id, date.AddDays(5), isFirst: false));

        (await RememberedAsync(id)).Should().BeEmpty();
        (await RemindersAsync(kind, id)).Should().ContainSingle().Which.State.Should().Be("sent");
    }

    /// <summary>A date that comes too near to remind anybody of it takes nothing away for good.</summary>
    [Theory]
    [InlineData("job", "is edited")]
    [InlineData("event", "is one of a series and moved alone")]
    [InlineData("listing", "is renewed")]
    public async Task A_members_own_reminder_is_set_again_when_a_date_that_was_too_near_is_put_off(
        string kind, string how)
    {
        await NewVerifiedMemberAsync();
        var (id, date) = (Guid.NewGuid(), Midnight(inDays: 10));
        await RemindMeAsync(kind, id, date);

        await DeliverAsync(Dated(DateTimeOffset.UtcNow.AddMinutes(30)));
        (await RemindersAsync(kind, id)).Should().ContainSingle().Which.State.Should().Be("cancelled");

        await DeliverAsync(Dated(date.AddDays(5)));
        (await RemindersAsync(kind, id)).Should().ContainSingle().Which.Should().BeEquivalentTo(
            new { State = "scheduled", ScheduledFor = date.AddDays(5).AddHours(-1) });

        IIntegrationEvent Dated(DateTimeOffset moment) => how switch
        {
            "is edited" => JobEdit(id, moment),
            "is renewed" => Publication(kind, id, moment, isFirst: false),
            _ => MovedAlone(id, date, moment)
        };
    }

    /// <summary>
    /// An event can come back with a date that leaves no time to remind anybody, or one that has gone by. Nobody is
    /// told, and when it is put right they are told of the new one.
    /// </summary>
    [Theory]
    [InlineData(30)]
    [InlineData(-60)]
    public async Task An_event_that_comes_back_too_near_is_remembered_once_it_is_put_off(int minutesAway)
    {
        await NewVerifiedMemberAsync();
        var (id, date) = (Guid.NewGuid(), Midnight(inDays: 10));
        await DeliverAsync(Publication("event", id, date, isFirst: true));
        await RemindMeAsync("event", id, date);
        await DeliverAsync(Gone("event", "is taken back to a draft", id));

        await DeliverAsync(
            Publication("event", id, DateTimeOffset.UtcNow.AddMinutes(minutesAway), isFirst: false));
        (await RememberedAsync(id)).Should().BeEmpty();
        (await RemindersAsync("event", id)).Should().ContainSingle().Which.State.Should().Be("cancelled");

        await DeliverAsync(EventEdit(id, date.AddDays(5)));
        (await RememberedAsync(id)).Should().ContainSingle()
            .Which.SubjectMoment.Should().Be(date.AddDays(5));
        (await RemindersAsync("event", id)).Should().ContainSingle().Which.Should().BeEquivalentTo(
            new { State = "scheduled", ScheduledFor = date.AddDays(5).AddHours(-1) });
    }

    /// <summary>Whoever does not want to be reminded is not reminded, whatever becomes of the event.</summary>
    [Theory]
    [InlineData("before it goes")]
    [InlineData("while it is gone")]
    public async Task A_reminder_that_its_member_cancelled_does_not_come_back(string when)
    {
        await NewVerifiedMemberAsync();
        var (id, date) = (Guid.NewGuid(), Midnight(inDays: 10));
        await RemindMeAsync("event", id, date);

        if (when == "before it goes")
        {
            await CancelRemindersAsync("event", id);
        }

        await DeliverAsync(Gone("event", "is called off", id));

        if (when == "while it is gone")
        {
            await CancelRemindersAsync("event", id);
        }

        await DeliverAsync(Publication("event", id, date.AddDays(5), isFirst: false));

        (await RemindersAsync("event", id)).Should().ContainSingle().Which.State.Should().Be("cancelled");
    }

    /// <summary>
    /// A thing can come back for some people only. Whoever set a reminder may not be one of them, and nothing here
    /// says who is. So a reminder comes back for the date that they know, and a new one is for whoever it belongs to.
    /// </summary>
    [Theory]
    [InlineData("event", "is taken back to a draft", "a guest", "the same date", "scheduled")]
    [InlineData("event", "is taken back to a draft", "a guest", "another date", "cancelled")]
    [InlineData("event", "is taken back to a draft", "its owner", "another date", "scheduled")]
    [InlineData("event", "is hidden", "a guest", "another date", "cancelled")]
    [InlineData("job", "closes", "a guest", "another date", "cancelled")]
    [InlineData("job", "closes", "its owner", "another date", "scheduled")]
    [InlineData("listing", "is filed away", "a guest", "another date", "cancelled")]
    [InlineData("listing", "is filed away", "its owner", "another date", "scheduled")]
    public async Task What_comes_back_for_some_people_only_tells_its_new_date_to_its_owner(
        string kind, string how, string who, string when, string state)
    {
        var member = await NewVerifiedMemberAsync();
        var (id, date) = (Guid.NewGuid(), Midnight(inDays: 10));
        var owner = who == "its owner" ? member : Guid.NewGuid();
        await DeliverAsync(Published(date, isForEverybody: true));
        await RemindMeAsync(kind, id, date);

        await DeliverAsync(Gone(kind, how, id));
        await DeliverAsync(Published(when == "the same date" ? date : date.AddDays(5), isForEverybody: false));

        (await RemindersAsync(kind, id)).Should().ContainSingle().Which.State.Should().Be(state);
        (await RememberedAsync(id)).Should().HaveCount(
            kind == "job" ? 0 : 1, "that of a job is for everybody or nobody");
        (await RememberedAsync(id)).All(horizon => horizon.Owners().Contains(owner)).Should().BeTrue();

        IIntegrationEvent Published(DateTimeOffset moment, bool isForEverybody) => kind switch
        {
            "job" => JobPublication(id, moment) with
            {
                EmployerUserId = owner,
                IsListedPublicly = isForEverybody,
                IsFirstPublication = isForEverybody
            },
            "event" => EventPublication(id, moment) with
            {
                OrganizerUserId = owner,
                IsListedPublicly = isForEverybody,
                IsFirstPublication = isForEverybody
            },
            _ => ListingPublication(id, moment) with
            {
                SellerUserId = owner,
                IsListedPublicly = isForEverybody,
                IsFirstPublication = isForEverybody
            }
        };
    }

    // ════════════════════════════════════════════════════════════════════════════════════════
    // W12-GAP-009 — a registration read from the organization's side.
    // ════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// One RSVP produces the attendee's run and the organization's, and they are two runs.
    /// <para>
    /// Two triggers over one contract, from one consumer — the shape DSP1003 requires, because two
    /// consumers over one contract would be two settlement owners inside one module.
    /// </para>
    /// </summary>
    [Fact]
    public async Task One_registration_produces_the_attendees_run_and_the_organizations()
    {
        var (attendee, attendeeToken) = await NewMemberAsync();

        var attendeeRule = await CreateAutomationAsync(
            "When I register",
            trigger: "event.rsvpConfirmed",
            activate: true);

        // A real organization, created through its own route, so its creator is a real administrator
        // in B12's own membership table. The scope authority reads that table, which is why the test
        // below — a fabricated identifier — is refused.
        var (organizer, organizerToken) = await NewMemberAsync();
        var organizationId = await CreateOrganizationAsync();

        // `notify.organization`, the broadcast Wave 11 shipped granted to nobody. Creating and
        // activating it at all is the assertion that B12's new authority grants
        // `automations.organization` to an administrator — the creator of the body. (Since 11 Sep 2026
        // an organization's automation may also carry `notify.self`, which tells the member who wrote
        // it; this test is about the grant, so it keeps the action only the grant unlocks.)
        var organizationRule = await CreateAutomationAsync(
            "When somebody registers for ours",
            trigger: "organization.registrationReceived",
            action: "notify.organization",
            ownerKind: "organization",
            ownerId: organizationId,
            activate: true);

        await PublishAsync(new RsvpSubmittedIntegrationEvent
        {
            RsvpId = Guid.NewGuid(),
            CommunityEventId = Guid.NewGuid(),
            OrganizationId = organizationId,
            AttendeeUserId = attendee,
            Status = "Going",
            PartySize = 2,
            GoingCount = 41,
            RespondedAt = DateTimeOffset.UtcNow,
            OrganizerUserId = organizer,
            EventStartsAt = DateTimeOffset.UtcNow.AddDays(10),
            EventTitle = "Lagos Supper Club"
        });

        await Factory.DrainOutboxAsync();

        Api.Authenticate(attendeeToken);
        (await RunsForAsync(attendeeRule.Id)).Items
            .Should().ContainSingle("the attendee registered");

        Api.Authenticate(organizerToken);
        var organizationRuns = await RunsForAsync(organizationRule.Id);
        var run = organizationRuns.Items.Should().ContainSingle().Subject;

        run.TriggerSummary.Should().Contain("Lagos Supper Club");
        run.TriggerSummary.Should().NotContain(
            attendee.ToString(),
            "a broadcast about somebody registering must not carry who registered");
    }

    /// <summary>
    /// Somebody with no role in an organization may not automate for it.
    /// <para>
    /// <b>The half of the new authority that matters most.</b> Wave 11 granted
    /// <c>automations.organization</c> to nobody, which was safe by being useless; Wave 12 grants it,
    /// and what must stay true is that it is granted to the right people. A fabricated organization
    /// identifier is the shape an IDOR takes here.
    /// </para>
    /// </summary>
    [Fact]
    public async Task A_stranger_may_not_create_an_automation_for_an_organization()
    {
        await NewVerifiedMemberAsync();

        var response = await HttpClient.PostAsJsonAsync(
            Automations,
            new
            {
                name = "Not mine to automate",
                trigger = new { key = "organization.registrationReceived" },
                actions = new[] { new { key = "notify.self" } },
                status = "DRAFT",
                scope = new { ownerKind = "organization", ownerId = Guid.NewGuid() },
                idempotencyKey = Guid.NewGuid().ToString("N")
            },
            JsonOptions);

        response.IsSuccessStatusCode.Should().BeFalse(
            "a member with no role in an organization may not automate for it");
    }

    // ════════════════════════════════════════════════════════════════════════════════════════
    // W12-GAP-014 … 018 — the conditions no payload may answer.
    // ════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// A trigger payload can never satisfy an externally-sourced condition.
    /// <para>
    /// <b>The security property behind the whole read-port design.</b> The consumer that publishes a
    /// listing update writes a values bag; if <c>walletBalance</c> were read from it, any module that
    /// publishes an event could decide whether a member's balance condition matched. This asserts the
    /// separation end to end rather than at unit level, because the separation lives in the shape of
    /// the context the engine builds.
    /// </para>
    /// </summary>
    [Fact]
    public async Task A_balance_condition_is_never_satisfied_by_a_trigger_payload()
    {
        var member = await NewVerifiedMemberAsync();

        var automation = await CreateAutomationAsync(
            "Only when I am flush",
            trigger: "job.applicationStatusChanged",
            activate: true,
            conditions:
            [
                new { key = "walletBalance", @operator = "greaterThan", value = "1" }
            ]);

        await PublishAsync(new ApplicationStatusChangedIntegrationEvent
        {
            ApplicationId = Guid.NewGuid(),
            JobId = Guid.NewGuid(),
            EmployerId = Guid.NewGuid(),
            CandidateId = Guid.NewGuid(),
            PreviousStatus = "Submitted",
            CurrentStatus = "Shortlisted",
            IsFirstEmployerResponse = true,
            ChangedAt = DateTimeOffset.UtcNow,
            CandidateUserId = member
        });

        await Factory.DrainOutboxAsync();

        var run = (await RunsForAsync(automation.Id)).Items.Should().ContainSingle().Subject;

        // The member has no wallet in this host, so the Financial source omits the key and the
        // condition fails closed. What must never happen is a match — and it must not happen whether
        // the source answered nothing or a payload carried a number.
        run.Status.Should().Be("SKIPPED");
        run.ConditionOutcomes.Should().ContainSingle();
        run.ConditionOutcomes[0].Matched.Should().BeFalse(
            "an unanswerable condition must never let a run through");

        run.ActionOutcomes.Should().BeEmpty("nothing was attempted");
    }

    /// <summary>
    /// The three read ports are registered by their owning modules, not by the automation platform.
    /// <para>
    /// Resolved from the host's own container, so a module that stopped registering one — or a seam
    /// moved back somewhere no module can reference — fails here rather than at the first run whose
    /// condition silently starts failing closed.
    /// </para>
    /// </summary>
    [Fact]
    public void The_owning_modules_answer_the_conditions_the_platform_cannot()
    {
        using var scope = Factory.Services.CreateScope();

        var sources = scope.ServiceProvider
            .GetServices<IAutomationConditionSource>()
            .ToList();

        sources.SelectMany(source => source.Answers)
            .Should().Contain(
            [
                AutomationConditionKeys.WalletBalance,
                AutomationConditionKeys.SubscriptionActive,
                AutomationConditionKeys.CreatorStatus,
                AutomationConditionKeys.MetricAbove,
                AutomationConditionKeys.MetricBelow
            ],
            "every condition the catalogue marks as externally sourced has an owner");

        // No two sources claim one key: two opinions about a balance is the same problem two
        // capability sets over one community is.
        sources.SelectMany(source => source.Answers)
            .Should().OnlyHaveUniqueItems();
    }

    /// <summary>
    /// An automation with these checks is marked as working in full, wherever a member reads it.
    /// <para>
    /// Every route that returns an automation is read, because each of them maps it for itself. Until
    /// 23 Dec 2026 all of them said <c>PARTIAL</c> and the dry run called the checks a gap, while the
    /// catalogue offered the same five and the engine made them.
    /// </para>
    /// </summary>
    [Fact]
    public async Task An_automation_with_a_check_another_module_makes_is_connected_wherever_it_is_read()
    {
        await NewVerifiedMemberAsync();

        var rule = new
        {
            name = "When all of this is true",
            trigger = new { key = "manual.run" },
            conditions = new[]
            {
                new { key = "walletBalance", @operator = "greaterThan", value = "100" },
                new { key = "subscriptionActive", @operator = "isTrue", value = "true" },
                new { key = "creatorStatus", @operator = "equals", value = "VerifiedCreator" },
                new { key = "metricAbove", @operator = "greaterThan", value = "10" },
                new { key = "metricBelow", @operator = "lessThan", value = "1000" }
            },
            actions = new[] { new { key = "notify.self" } },
            idempotencyKey = Guid.NewGuid().ToString("N")
        };

        var created = await ReadAsync<AutomationDto>(
            await HttpClient.PostAsJsonAsync(Automations, rule, JsonOptions));
        var address = $"{Automations}/{created.Id}";

        var answers = new Dictionary<string, AutomationDto>
        {
            ["saving it"] = created,
            ["saving it again with the same key"] = await ReadAsync<AutomationDto>(
                await HttpClient.PostAsJsonAsync(Automations, rule, JsonOptions)),
            ["opening it"] = await ReadAsync<AutomationDto>(await HttpClient.GetAsync(address)),
            ["listing it"] = (await ReadAsync<PageDto<AutomationDto>>(
                await HttpClient.GetAsync(Automations))).Items.Single(),
            ["renaming it"] = await ReadAsync<AutomationDto>(
                await HttpClient.PatchAsJsonAsync(address, new { name = "Renamed" }, JsonOptions)),
            ["turning it on"] = (await ReadAsync<StatusChangedDto>(
                await HttpClient.PatchAsJsonAsync(
                    $"{address}/status", new { status = "ACTIVE" }, JsonOptions))).Automation
        };

        var dryRun = await ReadAsync<SimulationDto>(
            await HttpClient.PostAsJsonAsync(
                $"{Automations}/simulate",
                new { rule.name, rule.trigger, rule.conditions, rule.actions },
                JsonOptions));

        var catalogue = await ReadAsync<CatalogDto>(
            await HttpClient.GetAsync($"{Automations}/catalog"));

        using var everyAnswer = new AssertionScope();

        foreach (var (route, automation) in answers)
        {
            automation.Support.Should().Be("CONNECTED", "a module answers every check in it ({0})", route);
            automation.GapIds.Should().BeEmpty("nothing in it is missing ({0})", route);
        }

        foreach (var check in rule.conditions)
        {
            var dependency = dryRun.Dependencies.Single(
                needed => needed.Kind == "condition" && needed.Label == check.key);

            dependency.State.Should().Be("met", "a module answers {0}", check.key);
            dependency.Detail.Should().Be("The platform can check this.");
            dependency.GapId.Should().BeNull();

            catalogue.Conditions.Single(entry => entry.Key == check.key)
                .IsAvailable.Should().BeTrue("the builder offers {0}", check.key);
        }
    }

    /// <summary>
    /// The organization, creator and community scopes are answered by their owning modules.
    /// <para>
    /// Wave 11 shipped both broadcasts working and granted to nobody, because the seam lived in an
    /// assembly no owning module could reference. This is the assertion that the move made it
    /// reachable — and it names the owner kinds, so a module answering for everything cannot pass.
    /// </para>
    /// <para>
    /// <b>It used to assert that nothing answered for a community</b>, because the Community Directory
    /// had no backend and an authority for it would have been a module claiming a scope it did not
    /// own. Communities have had owners and administrators since 11 Sep 2026, and the module that
    /// records them answers for the scope; the assertion failed from that day until 17 Sep 2026.
    /// It now pins the owner instead.
    /// </para>
    /// </summary>
    [Fact]
    public void The_owning_modules_answer_for_the_scopes_the_platform_cannot()
    {
        using var scope = Factory.Services.CreateScope();

        var authorities = scope.ServiceProvider
            .GetServices<IAutomationScopeAuthority>()
            .ToList();

        var everyKind = Enum.GetValues<AutomationOwnerKind>().Length;

        var specific = authorities
            .Where(authority => authority.Handles.Count < everyKind)
            .SelectMany(authority => authority.Handles)
            .ToList();

        specific.Should().Contain(AutomationOwnerKind.Organization);
        specific.Should().Contain(AutomationOwnerKind.Creator);

        authorities
            .Where(authority => authority.Handles.Count < everyKind
                && authority.Handles.Contains(AutomationOwnerKind.Community))
            .Should().ContainSingle()
            .Which.Should().BeOfType<CommunityAutomationAuthority>(
                "the module that records who runs a community is the one that answers for it");

        specific.Should().OnlyHaveUniqueItems(
            "two authorities for one owner kind would be two opinions about who may act there");

        authorities.Should().Contain(
            authority => authority.Handles.Count == everyKind,
            "the deny-by-default floor stays registered underneath");
    }

    // ── Helpers ─────────────────────────────────────────────────────────────────────────────

    private async Task<Guid> NewVerifiedMemberAsync() => (await NewMemberAsync()).Id;

    /// <summary>
    /// A verified member, and the token to become them again.
    /// <para>
    /// Execution history is owner-filtered, so a test with two members has to read each one's runs as
    /// that member. Returning the token is what makes that possible without a second registration.
    /// </para>
    /// </summary>
    private async Task<(Guid Id, string Token)> NewMemberAsync()
    {
        var (_, auth) = await RegisterVerifiedMemberAsync();
        Api.Authenticate(auth.Tokens.AccessToken);
        return (auth.User.Id, auth.Tokens.AccessToken);
    }

    private async Task<Guid> CreateOrganizationAsync()
    {
        var response = await HttpClient.PostAsJsonAsync(
            "/api/v1/community-life/organizations",
            new
            {
                name = $"Association {Guid.NewGuid():N}",
                summary = "A body created by the integration suite.",
                organizationTypeKey = "cultural-association",
                countryCode = "GB",
                cityName = "London"
            },
            JsonOptions);

        return (await ReadAsync<OrganizationDto>(response)).OrganizationId;
    }

    /// <summary>The reminders that wait for it.</summary>
    private async Task<IReadOnlyList<AutomationSubjectHorizon>> RememberedAsync(Guid subjectId)
    {
        using var scope = Factory.Services.CreateScope();

        var reminders = await scope.ServiceProvider
            .GetRequiredService<IAutomationSubjectHorizonRepository>()
            .ListForSubjectAsync(subjectId);

        return [.. reminders.Where(reminder => reminder.Status == AutomationOccurrenceStatus.Pending)];
    }

    /// <summary>The reminders of members that wait for their time, whatever they are filed under.</summary>
    private async Task<IReadOnlyList<AutomationReminder>> PendingAsync(Guid subjectId)
    {
        using var scope = Factory.Services.CreateScope();

        var reminders = await scope.ServiceProvider
            .GetRequiredService<IAutomationReminderRepository>()
            .ListOpenBySubjectAsync(subjectId);

        return [.. reminders.Where(reminder => reminder.IsPending)];
    }

    /// <summary>What says that people can find something, for the first time or again.</summary>
    private static IIntegrationEvent Publication(string kind, Guid id, DateTimeOffset date, bool isFirst) =>
        kind switch
        {
            "job" => JobPublication(id, date) with { IsFirstPublication = isFirst },
            "event" => EventPublication(id, date) with { IsFirstPublication = isFirst },
            _ => ListingPublication(id, date) with { IsFirstPublication = isFirst }
        };

    /// <summary>What says that something is not there any more, for a while or for good.</summary>
    private static IIntegrationEvent Gone(string kind, string how, Guid id) => (kind, how) switch
    {
        ("job", "closes") => Closed(id),
        ("job", "is removed") => Removed(id),
        ("job", "is hidden") => Edited(id, isListedPublicly: false),
        ("job", "does not close any more") => JobEdit(id, null),
        ("event", "is called off") => EventCancellation(id),
        ("event", "is filed away") => EventRemoval(id, "Archived"),
        ("event", "is deleted") => EventRemoval(id, "Deleted"),
        ("event", "is taken back to a draft") => EventRemoval(id, "Draft"),
        ("event", "is hidden") => EventRemoval(id, "Hidden"),
        ("event", "is suspended") => EventRemoval(id, "Suspended"),
        ("viewing", "is called off") => ViewingEnd(id, "Cancelled"),
        ("viewing", "is over") => ViewingEnd(id, "Completed"),
        ("reservation", "is called off") => ReservationEnd(id),
        ("listing", "is filed away") => new ListingArchivedIntegrationEvent
        {
            ListingId = id,
            SellerId = Guid.NewGuid(),
            ArchivedAt = DateTimeOffset.UtcNow
        },
        ("listing", "is removed") => new ListingDeletedIntegrationEvent
        {
            ListingId = id,
            SellerId = Guid.NewGuid(),
            DeletedAt = DateTimeOffset.UtcNow
        },
        ("listing", "is sold out") => Sale(id, isSoldOut: true),
        _ => throw new ArgumentOutOfRangeException(nameof(how), $"Nothing says that a {kind} {how}.")
    };

    private static JobPublishedIntegrationEvent JobPublication(
        Guid jobId, DateTimeOffset closingAt) => new()
    {
        JobId = jobId,
        EmployerId = Guid.NewGuid(),
        EmployerName = "An employer",
        IsEmployerVerified = true,
        Title = "Software engineer",
        Slug = "software-engineer",
        CategoryKey = "technology",
        Tags = [],
        SkillKeys = [],
        CountryCode = "GB",
        WorkplaceType = "Remote",
        JobType = "FullTime",
        ExperienceLevel = "Mid",
        OffersVisaSponsorship = false,
        OffersRelocationAssistance = false,
        IsSalaryDisclosed = false,
        ClosingAt = closingAt,
        VacancyCount = 1,
        IsFirstPublication = true,
        PublishedAt = DateTimeOffset.UtcNow
    };

    /// <summary>What an edit says of a job that people can find and apply to.</summary>
    private static JobUpdatedIntegrationEvent JobEdit(Guid jobId, DateTimeOffset? closingAt) =>
        Edited(jobId, isListedPublicly: true) with
        {
            Title = "Software engineer",
            ClosingAt = closingAt,
            IsOpen = true
        };

    private static JobClosedIntegrationEvent Closed(Guid jobId) => new()
    {
        JobId = jobId,
        EmployerId = Guid.NewGuid(),
        Reason = "filled",
        ClosedAt = DateTimeOffset.UtcNow
    };

    private static JobArchivedIntegrationEvent Removed(Guid jobId) => new()
    {
        JobId = jobId,
        EmployerId = Guid.NewGuid(),
        ArchivedAt = DateTimeOffset.UtcNow
    };

    private static EventPublishedIntegrationEvent EventPublication(Guid eventId, DateTimeOffset startsAt) => new()
    {
        CommunityEventId = eventId,
        OrganizerUserId = Organiser,
        IsOrganizerVerified = true,
        Title = "Harvest supper",
        Slug = "harvest-supper",
        CategoryKey = "community",
        StartsAt = startsAt,
        EndsAt = startsAt.AddHours(3),
        TimeZoneId = "UTC",
        AttendanceMode = "InPerson",
        CountryCode = "GB",
        IsFree = true,
        IsFamilyFriendly = true,
        IsChildFriendly = true,
        IsStudentFocused = false,
        RequiresRsvp = false,
        IsFirstPublication = true,
        PublishedAt = DateTimeOffset.UtcNow,
        IsListedPublicly = true
    };

    /// <summary>What an edit says of an event that everybody can find.</summary>
    private static EventUpdatedIntegrationEvent EventEdit(Guid eventId, DateTimeOffset startsAt) => new()
    {
        CommunityEventId = eventId,
        OrganizerUserId = Organiser,
        Title = "Harvest supper",
        Slug = "harvest-supper",
        StartsAt = startsAt,
        EndsAt = startsAt.AddHours(3),
        TimeZoneId = "UTC",
        ChangedFields = ["StartsAt"],
        IsMaterialChange = true,
        AffectedAttendeeCount = 0,
        UpdatedAt = DateTimeOffset.UtcNow,
        IsListedPublicly = true
    };

    /// <summary>One date of a series that is moved while the others stay.</summary>
    private static EventOccurrenceRescheduledIntegrationEvent MovedAlone(
        Guid eventId, DateTimeOffset from, DateTimeOffset to) => new()
    {
        CommunityEventId = eventId,
        SeriesId = Guid.NewGuid(),
        Sequence = 1,
        Title = "Harvest supper",
        Slug = "harvest-supper",
        OriginalStartsAt = from,
        PreviousStartsAt = from,
        CurrentStartsAt = to,
        CurrentEndsAt = to.AddHours(3),
        TimeZoneId = "UTC",
        AffectedAttendeeCount = 0,
        OrganizerUserId = Organiser,
        RescheduledAt = DateTimeOffset.UtcNow,
        IsListedPublicly = true
    };

    private static EventCancelledIntegrationEvent EventCancellation(Guid eventId) => new()
    {
        CommunityEventId = eventId,
        OrganizerUserId = Organiser,
        Title = "Harvest supper",
        Slug = "harvest-supper",
        StartsAt = DateTimeOffset.UtcNow.AddHours(2),
        AffectedAttendeeCount = 0,
        IsModerationAction = false,
        CancelledAt = DateTimeOffset.UtcNow,
        IsListedPublicly = true
    };

    /// <summary>What says that an event is not where people found it, and what became of it.</summary>
    private static EventArchivedIntegrationEvent EventRemoval(Guid eventId, string state) => new()
    {
        CommunityEventId = eventId,
        OrganizerUserId = Organiser,
        Slug = "harvest-supper",
        CurrentState = state,
        IsModerationAction = state is "Hidden" or "Suspended",
        ArchivedAt = DateTimeOffset.UtcNow
    };

    private static ViewingCompletedIntegrationEvent ViewingEnd(Guid viewingId, string outcome) => new()
    {
        ViewingId = viewingId,
        ListingId = Guid.NewGuid(),
        LandlordId = Guid.NewGuid(),
        SeekerUserId = Guid.NewGuid(),
        Outcome = outcome,
        WasNoShow = false,
        CompletedAt = DateTimeOffset.UtcNow
    };

    private static MarketplaceReservationCancelled ReservationEnd(Guid reservationId) => new()
    {
        ReservationId = reservationId,
        ListingId = Guid.NewGuid(),
        SellerId = Guid.NewGuid(),
        BuyerUserId = Guid.NewGuid(),
        Quantity = 1,
        RemainingQuantity = 1,
        WasExpired = false,
        CancelledAt = DateTimeOffset.UtcNow
    };

    private static ListingPublishedIntegrationEvent ListingPublication(Guid listingId, DateTimeOffset expiresAt) =>
        new()
        {
            ListingId = listingId,
            SellerId = Guid.NewGuid(),
            SellerName = "Rose Hill Cycles",
            SellerType = "Individual",
            IsSellerVerified = false,
            Title = "Folding bicycle",
            Slug = "folding-bicycle",
            CategoryKey = "sports",
            Tags = [],
            ListingType = "FixedPrice",
            Condition = "Good",
            IsPriceDisclosed = false,
            IsNegotiable = false,
            Quantity = 1,
            CountryCode = "GB",
            OffersPickup = true,
            OffersDelivery = false,
            OffersShipping = false,
            ExpiresAt = expiresAt,
            IsFirstPublication = true,
            PublishedAt = DateTimeOffset.UtcNow
        };

    private static ListingSoldIntegrationEvent Sale(
        Guid listingId, bool isSoldOut, Guid? reservationId = null) => new()
    {
        ListingId = listingId,
        SellerId = Guid.NewGuid(),
        ReservationId = reservationId,
        Quantity = 1,
        CategoryKey = "sports",
        CountryCode = "GB",
        IsSoldOut = isSoldOut,
        SoldAt = DateTimeOffset.UtcNow
    };

    private static OfferCreatedIntegrationEvent Offer(
        Guid listingId, Guid sellerUserId, DateTimeOffset expiresAt) => new()
    {
        OfferId = Guid.NewGuid(),
        ListingId = listingId,
        ListingTitle = "Folding bicycle",
        SellerId = Guid.NewGuid(),
        SellerUserId = sellerUserId,
        BuyerUserId = Guid.NewGuid(),
        Amount = 40,
        CurrencyCode = "GBP",
        Quantity = 1,
        ExpiresAt = expiresAt,
        CreatedAt = DateTimeOffset.UtcNow
    };

    /// <summary>A whole second, so that it reads the same after a round trip.</summary>
    private static DateTimeOffset Midnight(int inDays) =>
        new(DateTime.UtcNow.Date.AddDays(inDays), TimeSpan.Zero);

    /// <summary>Sets a reminder an hour before, as the current member.</summary>
    private async Task RemindMeAsync(string kind, Guid subjectId, DateTimeOffset date, string anchor = "start")
    {
        await ReadAsync<ReminderDto>(await HttpClient.PostAsJsonAsync(
            $"{Automations}/reminders",
            new
            {
                subjectKind = kind,
                subjectId,
                subjectTitle = "Something to remember",
                subjectMoment = date,
                offsetMinutes = 60,
                anchor,
                timeZoneId = "UTC",
                idempotencyKey = Guid.NewGuid().ToString("N")
            },
            JsonOptions));

        (await RemindersAsync(kind, subjectId)).Should().ContainSingle()
            .Which.ScheduledFor.Should().Be(date.AddHours(-1));
    }

    private async Task<IReadOnlyList<ReminderDto>> RemindersAsync(string kind, Guid subjectId) =>
        await ReadAsync<IReadOnlyList<ReminderDto>>(await HttpClient.GetAsync(
            $"{Automations}/reminders?subjectKind={kind}&subjectId={subjectId}"));

    /// <summary>Takes back what the current member asked for.</summary>
    private async Task CancelRemindersAsync(string kind, Guid subjectId)
    {
        foreach (var reminder in await RemindersAsync(kind, subjectId))
        {
            (await ReadAsync<ReminderDto>(
                await HttpClient.DeleteAsync($"{Automations}/reminders/{reminder.ReminderId}")))
                .State.Should().Be("cancelled");
        }
    }

    /// <summary>What the sweep does when the time has come for everything that is said of a thing.</summary>
    private async Task EverythingWentOutAsync(Guid subjectId)
    {
        await MarkSentAsync(subjectId);

        using var scope = Factory.Services.CreateScope();
        var horizons = scope.ServiceProvider.GetRequiredService<IAutomationSubjectHorizonRepository>();

        foreach (var horizon in await horizons.ListForSubjectAsync(subjectId))
        {
            horizon.Complete(DateTimeOffset.UtcNow);
        }

        await horizons.SaveChangesAsync();
    }

    /// <summary>What the sweep does with a reminder whose time has come.</summary>
    private async Task MarkSentAsync(Guid subjectId)
    {
        using var scope = Factory.Services.CreateScope();
        var reminders = scope.ServiceProvider.GetRequiredService<IAutomationReminderRepository>();

        foreach (var reminder in await reminders.ListOpenBySubjectAsync(subjectId))
        {
            reminder.MarkSent(DateTimeOffset.UtcNow);
        }

        await reminders.SaveChangesAsync();
    }

    private async Task DeliverAsync(IIntegrationEvent message)
    {
        await Factory.PublishFactsAsync(message);
        await Factory.DrainOutboxAsync();
    }

    /// <summary>
    /// Delivers it, and then the very same message once more. The outbox does that when something fails after a
    /// message was handled.
    /// </summary>
    private async Task DeliverTwiceAsync(IIntegrationEvent message)
    {
        await DeliverAsync(message);

        using (var scope = Factory.Services.CreateScope())
        {
            await scope.ServiceProvider
                .GetRequiredService<MediatRIntegrationEventDispatcher>()
                .DispatchAsync([message]);

            await scope.ServiceProvider
                .GetRequiredService<Diaspora.Domain.Abstractions.IUnitOfWork>()
                .SaveChangesAsync();
        }

        await Factory.DrainOutboxAsync();
    }

    private async Task PublishAsync<T>(T integrationEvent)
        where T : IIntegrationEvent
    {
        using var scope = Factory.Services.CreateScope();

        await scope.ServiceProvider
            .GetRequiredService<IIntegrationEventPublisher>()
            .PublishAsync(integrationEvent);

        await scope.ServiceProvider
            .GetRequiredService<Diaspora.Domain.Abstractions.IUnitOfWork>()
            .SaveChangesAsync();
    }

    /// <summary>Saves a search as the current member, with alerts on.</summary>
    private async Task SaveSearchAsync(string subject, object criteria)
    {
        var response = await HttpClient.PostAsJsonAsync(
            $"{Automations}/saved-searches",
            new
            {
                subject,
                name = $"Watching {Guid.NewGuid():N}",
                criteria = JsonSerializer.Serialize(criteria, JsonOptions),
                alertsEnabled = true,
                alertFrequency = "instant",
                watchFor = new[] { "newMatch" }
            },
            JsonOptions);

        response.IsSuccessStatusCode.Should().BeTrue(await response.Content.ReadAsStringAsync());
    }

    private async Task<PageDto<RunDto>> RunsForAsync(string automationId) =>
        await ReadAsync<PageDto<RunDto>>(
            await HttpClient.GetAsync($"{Automations}/runs?automationId={automationId}"));

    private async Task<AutomationDto> CreateAutomationAsync(
        string name,
        string trigger = "manual.run",
        string action = "notify.self",
        bool activate = false,
        object[]? conditions = null,
        object[]? steps = null,
        string? ownerKind = null,
        Guid? ownerId = null)
    {
        var response = await HttpClient.PostAsJsonAsync(
            Automations,
            new
            {
                name,
                trigger = new { key = trigger },
                conditions = conditions ?? [],
                actions = steps ?? [new { key = action }],
                status = activate ? "ACTIVE" : "DRAFT",

                // The owner travels under `scope`, matching the client's own request shape: an
                // automation carries a scope and the server derives who it reaches from it.
                scope = ownerKind is null ? null : new { ownerKind, ownerId },
                idempotencyKey = Guid.NewGuid().ToString("N")
            },
            JsonOptions);

        return await ReadAsync<AutomationDto>(response);
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response)
    {
        response.IsSuccessStatusCode.Should().BeTrue(
            $"the request should have succeeded; body was {await response.Content.ReadAsStringAsync()}");

        var envelope = await response.Content.ReadFromJsonAsync<Envelope<T>>(JsonOptions);

        envelope.Should().NotBeNull();
        return envelope!.Data;
    }

    private sealed record Envelope<T>(T Data);

    private sealed record PageDto<T>(IReadOnlyList<T> Items, string? NextCursor, int? TotalCount);

    private sealed record AutomationDto(
        string Id, string Name, string Status, string Support, IReadOnlyList<string> GapIds);

    private sealed record StatusChangedDto(AutomationDto Automation);

    private sealed record SimulationDto(IReadOnlyList<DependencyDto> Dependencies);

    private sealed record DependencyDto(
        string Kind, string Label, string State, string Detail, string? GapId);

    private sealed record CatalogDto(IReadOnlyList<CatalogEntryDto> Conditions);

    private sealed record CatalogEntryDto(string Key, bool IsAvailable);

    private sealed record OrganizationDto(Guid OrganizationId);

    private sealed record ReminderDto(
        string ReminderId, string State, string Anchor, DateTimeOffset? ScheduledFor);

    private sealed record RunDto(
        string Id,
        string AutomationId,
        string Status,
        string TriggerSummary,
        string? FailureKind,
        IReadOnlyList<ConditionOutcomeDto> ConditionOutcomes,
        IReadOnlyList<ActionOutcomeDto> ActionOutcomes);

    private sealed record ConditionOutcomeDto(bool Matched, string EvaluatedBy, string Explanation);

    private sealed record ActionOutcomeDto(string ActionKey, string Status, string? SuppressionReason);
}
