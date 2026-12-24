using Diaspora.Application.Abstractions;
using Diaspora.Contracts.Events;
using Diaspora.Contracts.Trust.V1.Events;
using Diaspora.Contracts.Trust.V1.Verification;
using Diaspora.Modules.Trust.Application.EventHandlers;
using Diaspora.Modules.Trust.Application.Services;
using Diaspora.Modules.Trust.Domain;
using Diaspora.Modules.Trust.Domain.Events;
using Diaspora.Modules.Trust.Persistence;
using Diaspora.Platform.Messaging;
using Diaspora.SharedKernel.Identity;
using Diaspora.SharedKernel.Primitives;
using FluentAssertions;
using MediatR;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Xunit;

namespace Diaspora.UnitTests.Trust;

/// <summary>
/// What Trust tells Identity about a member's checks, and what it publishes when one is withdrawn.
/// <para>
/// Every test asks about every kind of check. One handler used to ask about none of them, and another kept its
/// own list with a kind missing, and a test naming only the kinds its author thought of would have passed both.
/// </para>
/// </summary>
public sealed class MemberVerificationTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);

    private static readonly UserId Member = UserId.From(Guid.Parse("11111111-1111-1111-1111-111111111111"));

    private static readonly UserId Reviewer = UserId.From(Guid.Parse("22222222-2222-2222-2222-222222222222"));

    private readonly IVerificationRequestRepository _verifications = Substitute.For<IVerificationRequestRepository>();
    private readonly Identity _identity = new();
    private readonly Outbox _outbox = new();

    public MemberVerificationTests() => Holds();

    public static TheoryData<VerificationType> EveryKind => [.. Enum.GetValues<VerificationType>()];

    [Fact]
    public void Three_kinds_of_check_verify_the_member() =>
        Enum.GetValues<VerificationType>().Where(type => type.VerifiesTheMember()).Should().BeEquivalentTo(
            [VerificationType.Diaspora, VerificationType.Identity, VerificationType.Country]);

    [Fact]
    public void Two_kinds_of_check_are_about_a_page_and_not_about_its_owner() =>
        Enum.GetValues<VerificationType>().Where(type => type.IsAboutAPage()).Should().BeEquivalentTo(
            [VerificationType.HousingListing, VerificationType.MarketplaceListing]);

    // ── Losing a check ───────────────────────────────────

    [Theory]
    [MemberData(nameof(EveryKind))]
    public async Task A_withdrawal_ends_the_members_verification_only_if_the_check_gave_it(VerificationType type)
    {
        await WithdrawAsync(Granted(type));

        _identity.Told.Should().Equal(type.VerifiesTheMember() ? [TrustDecisionOutcome.Revoked] : []);
        Withdrawal().EndedMemberVerification.Should().Be(type.VerifiesTheMember());
        Withdrawal().Partial.Should().BeFalse();
    }

    [Theory]
    [MemberData(nameof(EveryKind))]
    public async Task A_withdrawal_ends_nothing_while_another_check_verifies_the_member(VerificationType type)
    {
        Holds(Granted(VerificationType.Country));

        await WithdrawAsync(Granted(type));

        _identity.Told.Should().BeEmpty();
        Withdrawal().EndedMemberVerification.Should().BeFalse();
    }

    [Fact]
    public async Task A_check_on_something_they_run_does_not_keep_the_member_verified()
    {
        Holds(
            Granted(VerificationType.Business),
            Granted(VerificationType.Organization),
            Granted(VerificationType.Phone));

        await WithdrawAsync(Granted(VerificationType.Identity));

        _identity.Told.Should().Equal(TrustDecisionOutcome.Revoked);
    }

    /// <summary>The list still names the withdrawn check when it is read before the withdrawal is saved.</summary>
    [Fact]
    public async Task The_withdrawn_check_does_not_stand_in_for_itself()
    {
        var withdrawn = Granted(VerificationType.Identity);
        Holds(withdrawn);

        await WithdrawAsync(withdrawn);

        _identity.Told.Should().Equal(TrustDecisionOutcome.Revoked);
    }

    /// <summary>
    /// Location keeps one check for each country, so it has to be told which one the residency rests on now
    /// (24 Dec 2026).
    /// </summary>
    [Fact]
    public async Task A_withdrawn_country_check_names_the_other_one_on_that_country()
    {
        var withdrawn = Granted(VerificationType.Country, "MU");
        var other = Granted(VerificationType.Country, "MU");
        Holds(withdrawn, Granted(VerificationType.Country, "CA"), other);

        await WithdrawAsync(withdrawn);

        Withdrawal().ResidencyRestsOn.Should().Be(new StandingVerification
        {
            VerificationId = other.Id.Value,
            VerificationType = "Country",
            ApprovedAt = Now
        });
    }

    [Theory]
    [MemberData(nameof(EveryKind))]
    public async Task A_withdrawal_names_no_other_check_when_none_is_on_that_country(VerificationType type)
    {
        Holds(Granted(type), Granted(VerificationType.Country, "CA"));

        await WithdrawAsync(Granted(type, "MU"));

        Withdrawal().ResidencyRestsOn.Should().BeNull();
    }

    [Theory]
    [MemberData(nameof(EveryKind))]
    public async Task A_lapse_follows_the_same_rule(VerificationType type)
    {
        await LapseAsync(Granted(type));
        _identity.Told.Should().Equal(type.VerifiesTheMember() ? [TrustDecisionOutcome.Revoked] : []);

        _identity.Told.Clear();
        Holds(Granted(VerificationType.Diaspora));

        await LapseAsync(Granted(type));
        _identity.Told.Should().BeEmpty("another check verifies them");
    }

    // ── The way in ───────────────────────────────────

    /// <summary>Asking, being picked up and being answered move the account for exactly the same kinds.</summary>
    [Theory]
    [MemberData(nameof(EveryKind))]
    public async Task Asking_and_being_answered_move_the_account_for_the_same_kinds(VerificationType type)
    {
        var request = Queued(type);
        await HandleAsync<VerificationSubmittedDomainEvent>(
            new VerificationSubmittedEventHandler(
                _outbox, _identity, NullLogger<VerificationSubmittedEventHandler>.Instance),
            request);

        request.ClearDomainEvents();
        request.Assign(Reviewer, Now);
        await HandleAsync<VerificationStatusChangedDomainEvent>(
            new VerificationStatusChangedEventHandler(_identity), request);

        request.Approve(Reviewer, "Compliance", null, Now);
        await HandleAsync<VerificationApprovedDomainEvent>(
            new VerificationApprovedEventHandler(_outbox, _identity), request);

        await RefuseAsync(Queued(type));

        _identity.Told.Should().Equal(type.VerifiesTheMember()
            ?
            [
                TrustDecisionOutcome.Submitted,
                TrustDecisionOutcome.UnderReview,
                TrustDecisionOutcome.Granted,
                TrustDecisionOutcome.Rejected
            ]
            : []);
    }

    [Theory]
    [MemberData(nameof(EveryKind))]
    public async Task An_approval_says_whether_it_verifies_the_member(VerificationType type)
    {
        var request = Queued(type);
        request.Approve(Reviewer, "Compliance", null, Now);

        await HandleAsync<VerificationApprovedDomainEvent>(
            new VerificationApprovedEventHandler(_outbox, _identity), request);

        _outbox.Published.OfType<VerificationApprovedIntegrationEvent>().Should().ContainSingle()
            .Which.VerifiesMember.Should().Be(type.VerifiesTheMember());
    }

    // ── Part of a check ───────────────────────────────────

    /// <summary>
    /// The account stops waiting and gains nothing. No narrower event goes out: each says that somebody became a
    /// guide, a contributor or a verified organisation, and nobody did.
    /// </summary>
    [Theory]
    [MemberData(nameof(EveryKind))]
    public async Task Part_of_an_approval_gives_nothing(VerificationType type)
    {
        await HandleAsync<VerificationPartiallyApprovedDomainEvent>(
            new VerificationPartiallyApprovedEventHandler(_outbox, _identity), ApprovedInPart(type));

        _identity.Told.Should().Equal(type.VerifiesTheMember() ? [TrustDecisionOutcome.Unchanged] : []);

        var told = _outbox.Published.Should().ContainSingle()
            .Which.Should().BeOfType<VerificationApprovedIntegrationEvent>().Subject;
        told.Partial.Should().BeTrue();
        told.Details.Should().Be(StillNeeded);
        told.VerifiesMember.Should().BeFalse();
    }

    [Theory]
    [MemberData(nameof(EveryKind))]
    public async Task Withdrawing_part_of_an_approval_ends_nothing(VerificationType type)
    {
        await WithdrawAsync(ApprovedInPart(type));

        _identity.Told.Should().BeEmpty();
        Withdrawal().Partial.Should().BeTrue();
        Withdrawal().EndedMemberVerification.Should().BeFalse();
    }

    // ── A refusal ───────────────────────────────────

    /// <summary>It is still sent: somebody who asked again is waiting for an answer, and this is the answer.</summary>
    [Theory]
    [MemberData(nameof(EveryKind))]
    public async Task A_refusal_takes_nothing_while_another_check_verifies_the_member(VerificationType type)
    {
        Holds(Granted(VerificationType.Country));

        await RefuseAsync(Queued(type));

        _identity.Told.Should().Equal(type.VerifiesTheMember() ? [TrustDecisionOutcome.Unchanged] : []);
        _outbox.Published.OfType<VerificationRejectedIntegrationEvent>().Should().ContainSingle(
            "the member is told about the refusal either way");
    }

    [Fact]
    public async Task A_refusal_counts_when_only_something_they_run_was_checked()
    {
        Holds(Granted(VerificationType.Business), Granted(VerificationType.Phone));

        await RefuseAsync(Queued(VerificationType.Identity));

        _identity.Told.Should().Equal(TrustDecisionOutcome.Rejected);
    }

    // ── Checks ───────────────────────────────────

    /// <summary>Every check the member holds a grant for, as the repository would list them.</summary>
    private void Holds(params VerificationRequest[] granted) =>
        _verifications.ListGrantedAsync(Member, Now, Arg.Any<CancellationToken>()).Returns(granted);

    private static VerificationRequest Queued(VerificationType type, string? country = null)
    {
        var request = VerificationRequest.Open(Member, type, Now);

        if (country is not null)
        {
            request.WithResidencyClaim(country, arrivalDate: null, expertiseAreas: null);
        }

        request.AttachDocument(VerificationDocumentType.Other, "storage/key", Now);
        request.Queue(Now, TimeSpan.FromHours(48));

        return request;
    }

    private static VerificationRequest Granted(VerificationType type, string? country = null)
    {
        var request = Queued(type, country);
        request.Approve(Reviewer, "Compliance", null, Now);
        request.ClearDomainEvents();

        return request;
    }

    private const string StillNeeded = "The photo of the back of the card is missing.";

    private static VerificationRequest ApprovedInPart(VerificationType type)
    {
        var request = Queued(type);
        request.PartiallyApprove(Reviewer, "Compliance", StillNeeded, null, Now);

        return request;
    }

    private Task WithdrawAsync(VerificationRequest check)
    {
        check.Revoke(Reviewer, "Compliance", "The register has struck it off.", Now);

        return HandleAsync<VerificationRevokedDomainEvent>(
            new VerificationRevokedEventHandler(_outbox, _identity, _verifications), check);
    }

    private Task RefuseAsync(VerificationRequest check)
    {
        check.Reject(
            Reviewer, "Compliance", VerificationRejectionReason.ILLEGIBLE_DOCUMENT, "Too blurred to read.", Now);

        return HandleAsync<VerificationRejectedDomainEvent>(
            new VerificationRejectedEventHandler(_outbox, _identity, _verifications), check);
    }

    private Task LapseAsync(VerificationRequest check)
    {
        check.Expire(Now);

        return HandleAsync<VerificationExpiredDomainEvent>(
            new VerificationExpiredEventHandler(_outbox, _identity, _verifications), check);
    }

    private static Task HandleAsync<TEvent>(
        INotificationHandler<DomainEventNotification<TEvent>> handler, VerificationRequest check)
        where TEvent : class, IDomainEvent =>
        handler.Handle(
            new DomainEventNotification<TEvent>(check.DomainEvents.OfType<TEvent>().Last()), CancellationToken.None);

    private VerificationRevokedIntegrationEvent Withdrawal() =>
        _outbox.Published.OfType<VerificationRevokedIntegrationEvent>().Single();

    // ── Who hears about it ───────────────────────────────────

    /// <summary>Identity, as Trust sees it: the decisions it was sent, in order.</summary>
    private sealed class Identity : ITrustDecisionPublisher
    {
        public List<TrustDecisionOutcome> Told { get; } = [];

        public Task<bool> PublishAsync(
            UserId userId,
            TrustDecisionOutcome outcome,
            string? reason,
            string? decidedBy,
            CancellationToken cancellationToken = default)
        {
            userId.Should().Be(Member);
            Told.Add(outcome);

            return Task.FromResult(true);
        }
    }

    /// <summary>Every other module: the events that were published to them.</summary>
    private sealed class Outbox : IIntegrationEventPublisher
    {
        public List<IIntegrationEvent> Published { get; } = [];

        public Task PublishAsync(IIntegrationEvent integrationEvent, CancellationToken cancellationToken = default)
        {
            Published.Add(integrationEvent);

            return Task.CompletedTask;
        }
    }
}
