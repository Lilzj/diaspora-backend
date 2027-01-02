using System.Globalization;
using System.Reflection;
using Diaspora.Application.Abstractions;
using Diaspora.Contracts.Automation.V1.Events;
using Diaspora.Contracts.Community.V1.Events;
using Diaspora.Contracts.Community.V1.Follows;
using Diaspora.Contracts.CommunityLife.V1.Events;
using Diaspora.Contracts.CommunityProgramme.V1.Events;
using Diaspora.Contracts.Conversations.V1.Events;
using Diaspora.Contracts.Creator.V1.Events;
using Diaspora.Contracts.Events;
using Diaspora.Contracts.Financial.V1.Events;
using Diaspora.Contracts.Housing.V1.Events;
using Diaspora.Contracts.Identity.V1.Events;
using Diaspora.Contracts.Intelligence.V1.Events;
using Diaspora.Contracts.Jobs.V1.Events;
using Diaspora.Contracts.Knowledge.V1.Events;
using Diaspora.Contracts.Marketplace.V1.Events;
using Diaspora.Contracts.Moderation.V1.Events;
using Diaspora.Contracts.Notifications.V1;
using Diaspora.Domain.Abstractions;
using Diaspora.Domain.Identity.AccessStates;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Automation.Catalog;
using Diaspora.Modules.Notifications.Application.Consumers.Automation;
using Diaspora.Modules.Notifications.Application.Consumers.Creator;
using Diaspora.Modules.Notifications.Application.Consumers.Community;
using Diaspora.Modules.Notifications.Application.Consumers.CommunityLife;
using Diaspora.Modules.Notifications.Application.Consumers.Conversations;
using Diaspora.Modules.Notifications.Application.Consumers.Financial;
using Diaspora.Modules.Notifications.Application.Consumers.Identity;
using Diaspora.Modules.Notifications.Application.Consumers.Intelligence;
using Diaspora.Modules.Notifications.Application.Consumers.Jobs;
using Diaspora.Modules.Notifications.Application.Consumers.Marketplace;
using Diaspora.Modules.Notifications.Application.Consumers.Providers;
using Diaspora.Modules.Notifications.Application.Consumers.Trust;
using Diaspora.Modules.Notifications.Application.Dispatch;
using Diaspora.Modules.Notifications.Catalog.Rules;
using Diaspora.Modules.Notifications.Domain.Notifications;
using Diaspora.Modules.Notifications.Extensibility.Audiences;
using Diaspora.Modules.Notifications.Infrastructure.Realtime;
using Diaspora.Persistence;
using Diaspora.Platform.Communication;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

// Housing publishes a contract with this name as well.
using MarketplaceReservationCancelled = Diaspora.Contracts.Marketplace.V1.Events.ReservationCancelledIntegrationEvent;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// The outbox delivers a fact at least once, and a member is told about it once — 22 Dec 2026. A consumer
/// that named a group key had every repeat sent again.
/// <para>
/// The consumers are found rather than listed, so a new one is held to this from the day it is written. One
/// that chooses by a field needs that field stated in <see cref="State"/>, and fails until it is: a consumer
/// that tells nobody proves nothing.
/// </para>
/// </summary>
[Collection(SignalsCollection.Name)]
public sealed class NotificationRedeliveryTests : PooledIdentityTestBase
{
    /// <summary>One moment for every date in a fact, so a consumer that compares two always decides alike.</summary>
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    /// <summary>Whoever a consumer looks up, when the fact itself names nobody.</summary>
    private readonly Guid _person = Guid.NewGuid();

    private readonly Guid _interview = Guid.NewGuid();

    public NotificationRedeliveryTests(CustomWebApplicationFactory factory) : base(factory) { }

    /// <summary>Everything in the module that can tell a member something.</summary>
    public static TheoryData<Type> Consumers()
    {
        return new TheoryData<Type>(typeof(INotificationDispatcher).Assembly.GetTypes()
            .Where(type => !type.IsAbstract && type.GetConstructors().Any(TakesADispatcher))
            .OrderBy(type => type.Name, StringComparer.Ordinal));

        static bool TakesADispatcher(ConstructorInfo constructor) =>
            constructor.GetParameters().Any(parameter => parameter.ParameterType == typeof(INotificationDispatcher));
    }

    /// <summary>
    /// Ten days later, as a fact replayed from the dead letters can be. No rule's window reaches back that
    /// far, so what recognises the repeat is the fact itself.
    /// </summary>
    [Theory]
    [MemberData(nameof(Consumers))]
    public async Task A_fact_delivered_again_tells_nobody_again(Type consumer)
    {
        var fact = Sample(ContractOf(consumer));
        var people = PeopleIn(fact);

        await DeliverAsync(consumer, fact);
        var told = (await MessagesForAsync(people)).Count;

        await LetTenDaysPassAsync(people);
        await DeliverAsync(consumer, fact);
        var toldAgain = (await MessagesForAsync(people)).Count;

        told.Should().BePositive(
            "{0} told nobody about the sample, so this proves nothing: state the field it chooses by",
            consumer.Name);
        toldAgain.Should().Be(told);
    }

    /// <summary>The sweep above gives each consumer one fact, and this one has a rule for every answer.</summary>
    [Theory]
    [InlineData("UnderReview", "Approved", false)]
    [InlineData("UnderReview", "Rejected", true)]
    [InlineData("UnderReview", "Rejected", false)]
    [InlineData("AppealPending", "Rejected", false)]
    [InlineData("Approved", "Suspended", false)]
    [InlineData("Approved", "Expired", false)]
    public async Task Every_answer_to_a_creators_application_is_told_once(string from, string to, bool canAppeal)
    {
        var creator = Guid.NewGuid();
        var answer = Sample<CreatorVerificationDecidedIntegrationEvent>() with
        {
            MemberUserId = creator,
            PreviousState = from,
            CurrentState = to,
            CanAppeal = canAppeal
        };

        await DeliverAsync<CreatorVerificationDecidedConsumer>(answer, answer);

        (await MessagesForAsync(creator)).Should().ContainSingle();
    }

    // ── Two facts are two messages, however much they have in common ─────────────────────────

    [Fact]
    public async Task A_second_message_in_a_conversation_is_a_second_entry()
    {
        var conversation = Guid.NewGuid();
        var reader = Guid.NewGuid();

        await DeliverAsync<ConversationMessageSentConsumer>(Message(), Message());

        (await MessagesForAsync(reader)).Should().HaveCount(2);

        ConversationMessageSentIntegrationEvent Message() =>
            Sample<ConversationMessageSentIntegrationEvent>() with
            {
                ConversationId = conversation,
                RecipientUserIds = [reader]
            };
    }

    [Fact]
    public async Task A_second_comment_on_a_post_is_a_second_entry()
    {
        var post = Guid.NewGuid();
        var author = Guid.NewGuid();

        await DeliverAsync<CommunityCommentConsumer>(Comment(), Comment());

        (await MessagesForAsync(author)).Should().HaveCount(2);

        CommunityCommentAddedIntegrationEvent Comment() =>
            Sample<CommunityCommentAddedIntegrationEvent>() with { ContentId = post, ContentAuthorId = author };
    }

    [Fact]
    public async Task A_second_reaction_to_a_post_is_a_second_entry()
    {
        var post = Guid.NewGuid();
        var author = Guid.NewGuid();

        await DeliverAsync<CommunityReactionConsumer>(Reaction(), Reaction());

        (await MessagesForAsync(author)).Should().HaveCount(2);

        CommunityReactionAddedIntegrationEvent Reaction() =>
            Sample<CommunityReactionAddedIntegrationEvent>() with { ContentId = post, ContentAuthorId = author };
    }

    [Fact]
    public async Task A_second_offer_on_a_listing_is_a_second_entry()
    {
        var listing = Guid.NewGuid();
        var seller = Guid.NewGuid();

        await DeliverAsync<MarketplaceOfferCreatedConsumer>(Offer(), Offer());

        (await MessagesForAsync(seller)).Should().HaveCount(2);

        OfferCreatedIntegrationEvent Offer() =>
            Sample<OfferCreatedIntegrationEvent>() with { ListingId = listing, SellerUserId = seller };
    }

    [Fact]
    public async Task A_second_official_notice_for_a_country_is_a_second_entry()
    {
        await DeliverAsync<OfficialNoticePublishedConsumer>(Notice(), Notice());

        (await MessagesForAsync(_person)).Should().HaveCount(2);

        static OfficialNoticePublishedIntegrationEvent Notice() =>
            Sample<OfficialNoticePublishedIntegrationEvent>() with { CountryCode = "MU" };
    }

    /// <summary>A creator has one application for good, and a reviewer may need something else minutes later.</summary>
    [Fact]
    public async Task A_second_request_to_a_creator_is_a_second_entry()
    {
        var application = Guid.NewGuid();
        var creator = Guid.NewGuid();

        await DeliverAsync<CreatorVerificationInformationRequestedConsumer>(Request(), Request());

        (await MessagesForAsync(creator)).Should().HaveCount(2);

        CreatorVerificationInformationRequestedIntegrationEvent Request() =>
            Sample<CreatorVerificationInformationRequestedIntegrationEvent>() with
            {
                ApplicationId = application,
                MemberUserId = creator
            };
    }

    /// <summary>
    /// One contract carries everything that happens to an organisation's money, so each kind has a rule of its own. Two
    /// payments within the hour are two messages, and so is a wallet that is frozen, opened and frozen again.
    /// </summary>
    [Theory]
    [MemberData(nameof(WalletNotices))]
    public async Task Everything_about_an_organisations_money_is_told_once(string kind)
    {
        var organization = Guid.NewGuid();
        var owner = Guid.NewGuid();
        var (first, second) = (Notice(), Notice());

        await DeliverAsync<OrganizationWalletNoticeConsumer>(first, first, second);

        (await MessagesForAsync(owner)).Should().HaveCount(2);

        OrganizationWalletNoticeIntegrationEvent Notice() =>
            Sample<OrganizationWalletNoticeIntegrationEvent>() with
            {
                Kind = kind,
                OrganizationId = organization,
                RecipientUserId = owner
            };
    }

    public static TheoryData<string> WalletNotices() =>
        new(typeof(OrganizationWalletNoticeKinds).GetFields().Select(kind => (string)kind.GetRawConstantValue()!));

    /// <summary>An automation that tells its owner two things in one run says both.</summary>
    [Fact]
    public async Task A_second_message_from_an_automation_run_is_a_second_entry()
    {
        var run = Guid.NewGuid();
        var owner = Guid.NewGuid();

        await DeliverAsync<AutomationNotificationConsumer>(Request(), Request());

        (await MessagesForAsync(owner)).Should().HaveCount(2);

        AutomationDeliveryRequestedIntegrationEvent Request() =>
            Sample<AutomationDeliveryRequestedIntegrationEvent>() with { RunId = run, RecipientUserId = owner };
    }

    /// <summary>
    /// An event at seven is put off to a quarter to eight after its reminder went out. The same reminder is set
    /// again and is due within the hour. A message that arrives twice is still one.
    /// </summary>
    [Fact]
    public async Task A_reminder_that_is_set_again_is_a_second_entry_within_the_hour_too()
    {
        var reminder = Guid.NewGuid();
        var member = Guid.NewGuid();
        var (first, second) = (Due(), Due());

        await DeliverAsync<AutomationNotificationConsumer>(first, first, second);

        (await MessagesForAsync(member)).Should().HaveCount(2);

        AutomationDeliveryRequestedIntegrationEvent Due() =>
            Sample<AutomationDeliveryRequestedIntegrationEvent>() with
            {
                RunId = Guid.Empty,
                ActionId = reminder,
                RecipientUserId = member,
                Audience = AutomationNotificationKeys.ReminderAudience
            };
    }

    // ── A second change within the hour ─────────────────────────────────────────────────────────

    /// <summary>
    /// An event moved again, a role taken back, another person's review, the rest of a refund. These rules said
    /// null for their window, or said nothing, and both are the platform's hour, so nobody heard of the second.
    /// Some of these facts tell two people, so the rule says whose messages are counted.
    /// </summary>
    [Theory]
    [InlineData(typeof(CommunityModerationConsumer), "moderation.decision")]
    [InlineData(typeof(EventCancelledConsumer), "events.cancelled")]
    [InlineData(typeof(EventOccurrenceRescheduledConsumer), "events.rescheduled")]
    [InlineData(typeof(ProviderRecommendationReceivedConsumer), "provider.recommendation.received")]
    [InlineData(typeof(ProviderReviewReceivedConsumer), "provider.review.received")]
    [InlineData(typeof(RefundIssuedConsumer), "billing.refund.issued")]
    [InlineData(typeof(RsvpSubmittedConsumer), "events.rsvp.confirmed")]
    [InlineData(typeof(UserRoleChangedConsumer), "security.role.changed")]
    [InlineData(typeof(VerificationMoreInformationConsumer), "trust.verification.more-information")]
    public async Task A_second_change_within_the_hour_is_told_too(Type consumer, string rule)
    {
        var change = (IntegrationEvent)Sample(ContractOf(consumer));

        await DeliverAsync(consumer, change);
        await DeliverAsync(consumer, change with { EventId = Guid.NewGuid() });

        (await MessagesForAsync(PeopleIn(change))).Count(message => message.RuleKey == rule).Should().Be(2);
    }

    /// <summary>Every state somebody else can put an account in, as the account itself names them.</summary>
    public static TheoryData<string> Restrictions() =>
        new(AccessState.All.Where(state => state.IsRestricted).Select(state => state.Name));

    /// <summary>The last a member heard was that they were suspended, when they had been let back.</summary>
    [Theory]
    [MemberData(nameof(Restrictions))]
    public async Task A_restriction_lifted_within_the_hour_is_told_too(string restricted)
    {
        await DeliverAsync<UserAccessStateChangedConsumer>(Moved("Verified", restricted), Moved(restricted, "Verified"));

        (await MessagesForAsync(_person)).Should().HaveCount(2);
    }

    /// <summary>
    /// A reviewer can open a check and decide it in minutes. Trust tells the member the answer, and each of
    /// these would be an email as well.
    /// </summary>
    [Fact]
    public async Task A_check_opened_and_decided_within_the_hour_is_one_message()
    {
        await DeliverAsync<UserAccessStateChangedConsumer>(
            Moved("VerificationPending", "VerificationUnderReview"),
            Moved("VerificationUnderReview", "Verified"));

        (await MessagesForAsync(_person)).Should().ContainSingle();
    }

    /// <summary>
    /// Saving one date of a series publishes a move even when it starts when it did. The hour hid all but the
    /// first of those, and "this event now starts at six" is no news to somebody who was coming at six.
    /// </summary>
    [Fact]
    public async Task A_date_saved_without_moving_tells_nobody()
    {
        await DeliverAsync<EventOccurrenceRescheduledConsumer>(Date(Now));
        (await MessagesForAsync(_person)).Should().BeEmpty();

        await DeliverAsync<EventOccurrenceRescheduledConsumer>(Date(Now.AddHours(1)));
        (await MessagesForAsync(_person)).Should().ContainSingle();

        static EventOccurrenceRescheduledIntegrationEvent Date(DateTimeOffset start) =>
            Sample<EventOccurrenceRescheduledIntegrationEvent>() with { PreviousStartsAt = Now, CurrentStartsAt = start };
    }

    private UserAccessStateChangedIntegrationEvent Moved(string from, string to) =>
        Sample<UserAccessStateChangedIntegrationEvent>() with { UserId = _person, FromState = from, ToState = to };

    // ── The ways one fact could still become two messages ────────────────────────────────────

    [Fact]
    public async Task A_fact_that_names_somebody_twice_tells_them_once()
    {
        var reader = Guid.NewGuid();

        await DeliverAsync<ConversationMessageSentConsumer>(
            Sample<ConversationMessageSentIntegrationEvent>() with { RecipientUserIds = [reader, reader] });

        (await MessagesForAsync(reader)).Should().ContainSingle();
    }

    [Fact]
    public async Task A_message_its_reader_deleted_does_not_come_back()
    {
        var (_, reader) = await RegisterAndVerifyAsync();
        Api.Authenticate(reader.Tokens.AccessToken);

        var fact = Sample<ConversationMessageSentIntegrationEvent>() with { RecipientUserIds = [reader.User.Id] };

        await DeliverAsync<ConversationMessageSentConsumer>(fact);
        var message = (await MessagesForAsync(reader.User.Id)).Should().ContainSingle().Subject;

        var deleted = await HttpClient.DeleteAsync($"/api/v1/notifications/{message.Id.Value}");
        deleted.IsSuccessStatusCode.Should().BeTrue(await deleted.Content.ReadAsStringAsync());

        await DeliverAsync<ConversationMessageSentConsumer>(fact);

        (await MessagesForAsync(reader.User.Id)).Should().ContainSingle().Which.IsDeleted.Should().BeTrue();
    }

    /// <summary>
    /// A lease that lapses while a delivery is still running lets a second one start beside it, and neither
    /// can see what the other has not saved. The database refuses the later of the two, and the outbox tries
    /// that one again.
    /// </summary>
    [Fact]
    public async Task Two_deliveries_of_one_fact_at_the_same_moment_leave_one_message()
    {
        var fact = Sample<ConversationMessageSentIntegrationEvent>();

        using var first = Factory.Services.CreateScope();
        using var second = Factory.Services.CreateScope();

        await ConsumeAsync(typeof(ConversationMessageSentConsumer), fact, first.ServiceProvider);
        await ConsumeAsync(typeof(ConversationMessageSentConsumer), fact, second.ServiceProvider);

        await SaveAsync(first);
        await FluentActions.Awaiting(() => SaveAsync(second)).Should().ThrowAsync<DuplicateRecordException>();

        await DeliverAsync<ConversationMessageSentConsumer>(fact);

        (await MessagesForAsync([.. fact.RecipientUserIds])).Should().ContainSingle();
    }

    // ── What moves takes its reminder with it ─────────────────────────────────────────────────

    /// <summary>
    /// An interview in 5 days, moved to 15 and then to 25. Whatever arrives twice, and after what, the candidate
    /// hears of each once and has one reminder waiting: the day before the last of them. They are all minutes
    /// apart, which is when a move used to be taken for the same news again.
    /// </summary>
    [Theory]
    [InlineData(new[] { 0, 1 })]
    [InlineData(new[] { 0, 1, 1 })]
    [InlineData(new[] { 0, 1, 0 })]
    [InlineData(new[] { 0, 1, 2, 1 })]
    public async Task A_moved_interview_has_one_reminder_and_it_is_for_the_new_time(int[] deliveries)
    {
        var facts = new[] { Interview(5, moved: false), Interview(15), Interview(25) };

        await DeliverAsync<InterviewScheduledConsumer>([.. deliveries.Select(each => facts[each])]);

        var messages = await MessagesForAsync(_person);

        messages.Count(message => message.RuleKey == "jobs.interview.scheduled")
            .Should().Be(deliveries.Distinct().Count());

        RemindersWaiting(messages).Should().ContainSingle()
            .Which.Should().BeCloseTo(facts[deliveries.Max()].ScheduledAt.AddDays(-1), TimeSpan.FromSeconds(1));
    }

    /// <summary>One booked for the same day is reminded of at once, and moving it does not take that back.</summary>
    [Fact]
    public async Task A_reminder_that_has_arrived_stays_when_the_interview_moves()
    {
        await DeliverAsync<InterviewScheduledConsumer>(Interview(0.5, moved: false), Interview(5));

        var reminders = (await MessagesForAsync(_person))
            .Where(message => message.RuleKey == "jobs.interview.reminder").ToList();

        reminders.Should().HaveCount(2).And.OnlyContain(message => !message.IsExpired && !message.IsDeleted);
        RemindersWaiting(reminders).Should().ContainSingle();
    }

    /// <summary>The same interview each time, so many days from now.</summary>
    private InterviewScheduledIntegrationEvent Interview(double days, bool moved = true) =>
        Sample<InterviewScheduledIntegrationEvent>() with
        {
            InterviewId = _interview,
            CandidateUserId = _person,
            ScheduledAt = Now.AddDays(days),
            IsReschedule = moved
        };

    /// <summary>When each reminder is due that was not taken back and has not come yet.</summary>
    private static List<DateTimeOffset> RemindersWaiting(IEnumerable<Notification> messages) =>
        [.. messages
            .Where(message => message.RuleKey == "jobs.interview.reminder" && !message.IsDeleted)
            .Select(message => message.Deliveries
                .Single(delivery => delivery.Channel == NotificationChannelKind.InApp).DeliverAfter)
            .Where(due => due > Now.AddHours(1))];

    // ── Where a message takes its reader ────────────────────────────────────────────────────────

    /// <summary>
    /// A template's link has holes in it and the fact fills them. A hole nobody fills leaves an address like
    /// <c>/guide/</c>, which passes for a screen by its first word and opens none.
    /// </summary>
    [Fact]
    public async Task Every_message_a_fact_makes_has_a_link_with_nothing_missing_from_it()
    {
        IEnumerable<Type> consumers = Consumers();
        var people = new HashSet<Guid>();

        foreach (var consumer in consumers)
        {
            var fact = Sample(ContractOf(consumer));
            people.UnionWith(PeopleIn(fact));

            await DeliverAsync(consumer, fact);
        }

        var messages = await MessagesForAsync([.. people]);

        messages.Should().HaveCountGreaterThanOrEqualTo(consumers.Count(), "each of them tells somebody something");

        var broken = messages
            .Where(message => message.TemplateKey != NotificationTemplateKeys.LearningPathUpdated)
            .Where(message => message.PrimaryLink is not { } link || link.Route.Split('/').Skip(1).Contains(string.Empty))
            .Select(message => $"{message.TemplateKey}: {message.PrimaryLink?.Route ?? "no link"}")
            .Distinct()
            .ToList();

        broken.Should().BeEmpty("tapping one of these opens nothing: {0}", string.Join(", ", broken));
    }

    // ── Delivering ───────────────────────────────────────────────────────────────────────────

    private async Task DeliverAsync<TConsumer>(params IIntegrationEvent[] facts)
    {
        foreach (var fact in facts)
        {
            await DeliverAsync(typeof(TConsumer), fact);
        }
    }

    /// <summary>One consumer, in a scope of its own that is saved after it, as the outbox runs it.</summary>
    private async Task DeliverAsync(Type consumer, IIntegrationEvent fact)
    {
        using var scope = Factory.Services.CreateScope();

        await ConsumeAsync(consumer, fact, scope.ServiceProvider);
        await SaveAsync(scope);
    }

    private Task ConsumeAsync(Type consumer, IIntegrationEvent fact, IServiceProvider services)
    {
        var instance = ActivatorUtilities.CreateInstance(new OnePersonAudience(_person, services), consumer);

        return HandAsync((dynamic)instance, (dynamic)fact);
    }

    private static Task HandAsync<TFact>(IntegrationEventHandler<TFact> consumer, TFact fact)
        where TFact : IIntegrationEvent =>
        consumer.Handle(new IntegrationEventNotification<TFact>(fact), CancellationToken.None);

    private static Task<int> SaveAsync(IServiceScope scope) =>
        scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();

    /// <summary>
    /// Moves what these people were told into the past. The message rather than the fact: a message is
    /// dated when it is saved, however old the fact is.
    /// </summary>
    private async Task LetTenDaysPassAsync(Guid[] people)
    {
        var recipients = people.Select(UserId.From).ToList();
        var then = Now.AddDays(-10);

        using var scope = Factory.Services.CreateScope();

        await scope.ServiceProvider.GetRequiredService<DiasporaDbContext>()
            .Set<Notification>()
            .Where(message => recipients.Contains(message.RecipientUserId))
            .ExecuteUpdateAsync(setters => setters.SetProperty(message => message.CreatedAt, then));
    }

    /// <summary>Every message these people have, the ones they deleted included.</summary>
    private async Task<IReadOnlyList<Notification>> MessagesForAsync(params Guid[] people)
    {
        var recipients = people.Select(UserId.From).ToList();

        using var scope = Factory.Services.CreateScope();

        return await scope.ServiceProvider.GetRequiredService<DiasporaDbContext>()
            .Set<Notification>()
            .AsNoTracking()
            .IgnoreQueryFilters()
            .Include(message => message.Deliveries)
            .Where(message => recipients.Contains(message.RecipientUserId))
            .ToListAsync();
    }

    // ── Facts ────────────────────────────────────────────────────────────────────────────────

    private static Type ContractOf(Type consumer)
    {
        for (var type = consumer; type is not null; type = type.BaseType)
        {
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IntegrationEventHandler<>))
            {
                return type.GetGenericArguments()[0];
            }
        }

        throw new InvalidOperationException(
            $"{consumer.Name} takes the dispatcher and consumes no published fact, so nothing says what it repeats.");
    }

    private static TFact Sample<TFact>() where TFact : IIntegrationEvent => (TFact)Sample(typeof(TFact));

    /// <summary>A fact with every field filled. Each identifier in it is new, so nobody in it is anybody else.</summary>
    private static IIntegrationEvent Sample(Type contract) => State((IIntegrationEvent)Filled(contract));

    private static object Filled(Type record)
    {
        var filled = Activator.CreateInstance(record)!;

        foreach (var property in record.GetProperties().Where(property => property.CanWrite))
        {
            property.SetValue(filled, MadeUp(property.PropertyType));
        }

        return filled;
    }

    /// <summary>
    /// What a fact has to say before its consumer tells anybody, or before its message can open anything. A
    /// consumer whose contract is not here is content with whatever was made up.
    /// </summary>
    private static IIntegrationEvent State(IIntegrationEvent fact) => fact switch
    {
        AutomationDeliveryRequestedIntegrationEvent request =>
            request with { Audience = AutomationNotificationKeys.OwnerAudience },
        CommunityCommentAddedIntegrationEvent comment => comment with { ContentType = "post" },
        CommunityContributionCompletedIntegrationEvent contribution => contribution with { IsAnonymous = false },
        CommunityMentionCreatedIntegrationEvent mention => mention with { ContentType = "post", TargetType = "User" },
        CommunityModerationDecidedIntegrationEvent decision => decision with { Action = "hide" },
        CommunityReactionAddedIntegrationEvent reaction => reaction with { ContentType = "post" },
        CreatorVerificationDecidedIntegrationEvent decision => decision with { CurrentState = "Approved" },
        DonationCompletedIntegrationEvent donation => donation with { IsAnonymous = false },
        EventOccurrenceRescheduledIntegrationEvent move => move with { CurrentStartsAt = Now.AddDays(1) },
        InterviewCancelledIntegrationEvent interview => interview with { ScheduledAt = Now.AddDays(1) },
        LandlordVerifiedIntegrationEvent landlord => landlord with { ListingId = null },
        LearningPathUpdatedIntegrationEvent path => path with { Status = "Published" },
        MarketplaceReservationCancelled reservation => reservation with { WasExpired = false },
        ModerationActionTakenIntegrationEvent action => action with { Outcome = "Remove" },
        OfferAnsweredIntegrationEvent answer => answer with { Status = "Withdrawn" },
        OfferRejectedIntegrationEvent offer => offer with { Status = "Withdrawn" },
        OrganizationWalletNoticeIntegrationEvent notice => notice with { Kind = OrganizationWalletNoticeKinds.Received },
        PlacementActivatedIntegrationEvent placement => placement with { IsRenewal = false },
        ProgrammeMembershipStatusChangedIntegrationEvent membership => membership with { CurrentStatus = "Approved" },
        RefundRequestDecidedIntegrationEvent decision => decision with { Decision = "Approved" },
        SubscriptionActivatedIntegrationEvent subscription => subscription with { IsRenewal = false },
        ViewingCompletedIntegrationEvent viewing =>
            viewing with { Outcome = "Cancelled", ScheduledFor = Now.AddDays(1) },
        WalletStatusChangedIntegrationEvent wallet => wallet with { OwnerType = "Personal" },
        WithdrawalStatusChangedIntegrationEvent withdrawal => withdrawal with { PreviousStatus = null },
        _ => fact
    };

    private static object MadeUp(Type type) => (Nullable.GetUnderlyingType(type) ?? type) switch
    {
        var kind when kind == typeof(Guid) => Guid.NewGuid(),
        var kind when kind == typeof(string) => "sample",
        var kind when kind == typeof(bool) => true,
        var kind when kind == typeof(DateTimeOffset) => Now,
        var kind when kind == typeof(DateOnly) => DateOnly.FromDateTime(Now.UtcDateTime),
        var kind when kind == typeof(TimeSpan) => TimeSpan.FromHours(1),
        var kind when kind == typeof(IReadOnlyList<Guid>) => new[] { Guid.NewGuid() },
        var kind when kind == typeof(IReadOnlyList<string>) => new[] { "sample" },

        // A record inside the fact, such as the check that a withdrawn one leaves standing.
        var kind when kind.IsClass => Filled(kind),
        var kind => Convert.ChangeType(1, kind, CultureInfo.InvariantCulture)
    };

    /// <summary>Everybody a fact names, and whoever its consumer would look up.</summary>
    private Guid[] PeopleIn(IIntegrationEvent fact) =>
    [
        _person,
        .. fact.GetType().GetProperties()
            .Select(property => property.GetValue(fact))
            .SelectMany(value => value switch
            {
                Guid id => new[] { id },
                IEnumerable<Guid> ids => ids,
                _ => Enumerable.Empty<Guid>()
            })
    ];

    /// <summary>
    /// The application's own services, except where a consumer asks who to tell: everybody who lives in a
    /// country, follows an author or is going to an event is the same one person.
    /// </summary>
    private sealed class OnePersonAudience :
        IServiceProvider,
        INotificationAudienceResolver,
        IMemberFollowerDirectory,
        IMemberProfileService,
        IRealtimeChannelAuthorizer
    {
        private readonly Guid _person;
        private readonly IServiceProvider _services;

        public OnePersonAudience(Guid person, IServiceProvider services)
        {
            _person = person;
            _services = services;
        }

        public bool IsAvailable => true;

        public string Module => "CommunityLife";

        public string ChannelPrefix => RealtimeChannels.CommunityEventPrefix;

        public object? GetService(Type serviceType)
        {
            if (serviceType == typeof(RealtimeChannelRegistry))
            {
                return new RealtimeChannelRegistry([this], NullLogger<RealtimeChannelRegistry>.Instance);
            }

            return serviceType.IsInstanceOfType(this) ? this : _services.GetService(serviceType);
        }

        public Task<IReadOnlyList<UserId>> ResolveCountryAudienceAsync(
            string countryCode, string categoryKey, int limit, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<UserId>>([UserId.From(_person)]);

        public Task<IReadOnlyList<UserId>> ListSubscribersAsync(
            string channel, int limit, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<UserId>>([UserId.From(_person)]);

        public Task<IReadOnlyList<Guid>> ListFollowerPageAsync(
            Guid memberUserId, int skip, int take, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<Guid>>([_person]);

        public Task<int> CountFollowersAsync(Guid memberUserId, CancellationToken cancellationToken = default) =>
            Task.FromResult(1);

        public Task<IReadOnlyDictionary<Guid, MemberProfile>> ResolveAsync(
            IReadOnlyCollection<UserId> userIds, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyDictionary<Guid, MemberProfile>>(userIds.ToDictionary(
                member => member.Value,
                member => new MemberProfile { UserId = member.Value, DisplayName = "Amara Okafor" }));

        public Task<bool> CanJoinAsync(
            UserId userId, string channel, CancellationToken cancellationToken = default) =>
            Task.FromResult(false);
    }
}
