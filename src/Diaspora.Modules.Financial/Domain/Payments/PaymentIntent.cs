using Diaspora.Domain.Abstractions;
using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Financial.Domain.Events;
using Diaspora.Modules.Financial.Domain.Identifiers;
using Diaspora.Modules.Financial.Domain.Policies;
using Diaspora.Modules.Financial.Domain.ValueObjects;
using Diaspora.SharedKernel.Primitives;

namespace Diaspora.Modules.Financial.Domain.Payments;

/// <summary>
/// One attempt to move money in from outside the platform, through its whole lifecycle.
/// <para>
/// <b>The state machine is on the aggregate and nowhere else.</b> Every transition is a method that
/// refuses when it does not apply, so there is no path — through a handler, a webhook, an operator
/// tool or a future adapter — that can move an intent somewhere it may not go. A payment that
/// quietly went backwards is the defect nobody finds until a reconciliation two months later.
/// </para>
/// <para>
/// <b>Nothing is ever overwritten.</b> A failure appends an attempt; a refund appends a record; a
/// cancellation sets a terminal status and stops. The intent accumulates its own history, which is
/// what makes "why was this member charged twice" answerable from one row and its children.
/// </para>
/// <para>
/// <b>The intent knows no provider.</b> <see cref="Gateway"/> holds whatever the registered adapter
/// said its name was, as a string, and nothing in this module switches on it.
/// </para>
/// <para>
/// <b><see cref="IdempotencyKey"/> is uniquely indexed.</b> A double-tapped pay button, a retried
/// mobile request and a webhook redelivery all arrive as the same key, and the database refuses the
/// second — rather than a handler check that a future refactor can step around.
/// </para>
/// </summary>
public sealed class PaymentIntent : AggregateRoot<PaymentIntentId>, IAuditableEntity
{
    private readonly List<PaymentAttempt> _attempts = [];
    private readonly List<RefundRecord> _refunds = [];

    private PaymentIntent(
        PaymentIntentId id,
        Guid payerUserId,
        FinancialAccountId accountId,
        Money amount,
        PaymentMethodKind methodKind,
        string description,
        DateTimeOffset createdAt,
        DateTimeOffset expiresAt) : base(id)
    {
        PayerUserId = payerUserId;
        AccountId = accountId;
        AmountMinorUnits = amount.MinorUnits;
        Currency = amount.Currency;
        Exponent = amount.Exponent;
        MethodKind = methodKind;
        Description = description;
        Status = PaymentIntentStatus.Draft;
        CreatedAt = createdAt;
        ExpiresAt = expiresAt;
    }

    private PaymentIntent() { }

    public Guid PayerUserId { get; private set; }

    public FinancialAccountId AccountId { get; private set; } = default!;

    public long AmountMinorUnits { get; private set; }

    public string Currency { get; private set; } = string.Empty;

    public int Exponent { get; private set; } = Money.DefaultExponent;

    public PaymentIntentStatus Status { get; private set; }

    public PaymentMethodKind MethodKind { get; private set; }

    public string Description { get; private set; } = string.Empty;

    /// <summary>
    /// Where captured money lands. Set once, at creation, and never afterwards — a purpose that
    /// could be changed after authorisation is a payment whose counterparty a second request could
    /// redirect.
    /// </summary>
    public PaymentPurpose Purpose { get; private set; } = PaymentPurpose.Purchase;

    /// <summary>The account that a direct payment goes to. Set once, like <see cref="Purpose"/>, and null for the rest.</summary>
    public FinancialAccountId? PayeeAccountId { get; private set; }

    public Guid? PayeeOwnerId { get; private set; }

    public FinancialAccountType? PayeeOwnerType { get; private set; }

    /// <summary>Whoever a direct payment goes to, or null for any other payment.</summary>
    public PaymentPayee? Payee =>
        PayeeAccountId is { } accountId && PayeeOwnerId is { } ownerId && PayeeOwnerType is { } ownerType
            ? new PaymentPayee(accountId, ownerId, ownerType)
            : null;

    /// <summary>The organization that a direct payment goes to, or null when it goes to a member or to nobody.</summary>
    public Guid? PayeeOrganizationId =>
        PayeeOwnerType == FinancialAccountType.Organization ? PayeeOwnerId : null;

    /// <summary>Whether this is a payment from one member to another, and this is one of the two.</summary>
    public bool IsBetween(Guid userId) =>
        Purpose == PaymentPurpose.DirectPayment && (PayerUserId == userId || WentTo(userId));

    /// <summary>Whether this is a direct payment to one member.</summary>
    public bool WentTo(Guid userId) =>
        PayeeOwnerType == FinancialAccountType.Personal && PayeeOwnerId == userId;

    /// <summary>What the payment is for. Never resolved here.</summary>
    public MonetizationSubjectType? SubjectType { get; private set; }

    public Guid? SubjectId { get; private set; }

    /// <summary>The subject as a value object, rebuilt on read. See <c>LedgerEntry.Subject</c>.</summary>
    public SubjectReference? Subject =>
        SubjectType is { } type && SubjectId is { } id
            ? SubjectReference.Create(type, id)
            : null;

    /// <summary>Whatever the registered adapter calls itself. Null until one has seen the intent.</summary>
    public string? GatewayProvider { get; private set; }

    /// <summary>
    /// The provider's own identifier. The reconciliation key. While somebody is at a page of the provider, it is that page.
    /// </summary>
    public string? GatewayExternalReference { get; private set; }

    /// <summary>The provider's own status string, kept unmapped for support.</summary>
    public string? GatewayExternalStatus { get; private set; }

    /// <summary>The gateway reference as a value object, rebuilt on read.</summary>
    public GatewayReference? Gateway =>
        GatewayProvider is { } provider && GatewayExternalReference is { } reference
            ? GatewayReference.Create(provider, reference, GatewayExternalStatus)
            : null;

    /// <summary>How much has actually been taken. Zero until capture.</summary>
    public long CapturedMinorUnits { get; private set; }

    /// <summary>How much has been returned. Zero until a refund.</summary>
    public long RefundedMinorUnits { get; private set; }

    /// <summary>Unique when present. See the class summary.</summary>
    public string? IdempotencyKey { get; private set; }

    public string? CountryCode { get; private set; }

    /// <summary>
    /// What the client must do next, when the issuer wants something — a redirect URL, a challenge
    /// token. Opaque here and passed straight through; interpreting it would be provider knowledge.
    /// </summary>
    public string? NextActionPayload { get; private set; }

    public string? FailureCode { get; private set; }

    public string? FailureMessage { get; private set; }

    public DateTimeOffset ExpiresAt { get; private set; }

    public DateTimeOffset? AuthorizedAt { get; private set; }

    public DateTimeOffset? CapturedAt { get; private set; }

    public DateTimeOffset? SettledAt { get; private set; }

    public DateTimeOffset? TerminatedAt { get; private set; }

    /// <summary>Bumped on every change. The optimistic-concurrency token.</summary>
    public int Revision { get; private set; }

    public IReadOnlyList<PaymentAttempt> Attempts => _attempts.AsReadOnly();

    public IReadOnlyList<RefundRecord> Refunds => _refunds.AsReadOnly();

    public DateTimeOffset CreatedAt { get; private set; }

    public string? CreatedBy { get; private set; }

    public DateTimeOffset? ModifiedAt { get; private set; }

    public string? ModifiedBy { get; private set; }

    public Money Amount => Money.FromMinorUnits(AmountMinorUnits, Currency, Exponent);

    public Money Captured => Money.FromMinorUnits(CapturedMinorUnits, Currency, Exponent);

    public Money Refunded => Money.FromMinorUnits(RefundedMinorUnits, Currency, Exponent);

    /// <summary>The refund that a provider was asked for and has not answered. There is one at a time.</summary>
    public RefundRecord? RefundUnderWay => _refunds.Find(refund => refund.Status == RefundStatus.Pending);

    /// <summary>What is still refundable. A refund that may be on its way is not.</summary>
    public Money RefundableRemaining =>
        Money.FromMinorUnits(
            Math.Max(0, CapturedMinorUnits - RefundedMinorUnits - (RefundUnderWay?.AmountMinorUnits ?? 0)),
            Currency,
            Exponent);

    public bool IsTerminal => Status is PaymentIntentStatus.Failed
        or PaymentIntentStatus.Cancelled
        or PaymentIntentStatus.Expired
        or PaymentIntentStatus.Refunded;

    /// <summary>Whether no money has come for it, so far or for good.</summary>
    public bool IsUnpaid => Status is not (PaymentIntentStatus.Captured
        or PaymentIntentStatus.Settled
        or PaymentIntentStatus.Refunded);

    /// <summary>Whether it ended without any money: it failed, was stopped, or ran out.</summary>
    public bool EndedUnpaid => IsTerminal && IsUnpaid;

    public static PaymentIntent Create(
        PaymentIntentId id,
        Guid payerUserId,
        FinancialAccountId accountId,
        Money amount,
        PaymentMethodKind methodKind,
        string description,
        DateTimeOffset createdAt,
        SubjectReference? subject = null,
        string? idempotencyKey = null,
        string? countryCode = null,
        int lifetimeHours = FinancialLimits.PaymentIntentLifetimeHours,
        PaymentPurpose purpose = PaymentPurpose.Purchase,
        PaymentPayee? payee = null)
    {
        ArgumentNullException.ThrowIfNull(id);
        ArgumentNullException.ThrowIfNull(accountId);
        ArgumentNullException.ThrowIfNull(amount);
        ArgumentException.ThrowIfNullOrWhiteSpace(description);

        if (amount.IsZero)
        {
            throw new DomainException(
                "A payment intent for nothing is not a payment. Grant credit instead.",
                FinancialErrorCodes.AmountInvalid);
        }

        if ((purpose == PaymentPurpose.DirectPayment) != (payee is not null))
        {
            throw new DomainException(
                "A direct payment goes to somebody, and no other payment does.",
                FinancialErrorCodes.DirectPaymentPayeeInvalid);
        }

        if (payee?.AccountId == accountId)
        {
            throw new DomainException(
                "Nobody pays themselves.", FinancialErrorCodes.DirectPaymentPayeeInvalid);
        }

        var intent = new PaymentIntent(
            id, payerUserId, accountId, amount, methodKind, description.Trim(),
            createdAt, createdAt.AddHours(lifetimeHours))
        {
            Purpose = purpose,
            PayeeAccountId = payee?.AccountId,
            PayeeOwnerId = payee?.OwnerId,
            PayeeOwnerType = payee?.OwnerType,
            SubjectType = subject?.SubjectType,
            SubjectId = subject?.SubjectId,
            IdempotencyKey = string.IsNullOrWhiteSpace(idempotencyKey)
                ? null
                : idempotencyKey.Trim(),
            CountryCode = string.IsNullOrWhiteSpace(countryCode)
                ? null
                : countryCode.Trim().ToUpperInvariant()
        };

        intent.RaiseDomainEvent(new PaymentIntentCreatedDomainEvent
        {
            PaymentIntentId = id,
            PayerUserId = payerUserId,
            AmountMinorUnits = amount.MinorUnits,
            Currency = amount.Currency,
            MethodKind = methodKind,
            SubjectType = subject?.SubjectType,
            SubjectId = subject?.SubjectId,
            CountryCode = intent.CountryCode,
            ExpiresAt = intent.ExpiresAt,
            CreatedAt = createdAt
        });

        return intent;
    }

    /// <summary>Hands the intent to a gateway. Draft to pending.</summary>
    public void Submit(Guid attemptId, DateTimeOffset now, string? provider = null)
    {
        Require(PaymentIntentStatus.Draft, PaymentIntentStatus.Pending);

        Status = PaymentIntentStatus.Pending;
        _attempts.Add(PaymentAttempt.Record(
            attemptId, _attempts.Count + 1, PaymentAttemptStatus.Initiated, now, provider));
        Touch(now);
    }

    /// <summary>
    /// The issuer wants the payer to do something. Stays pending; records the attempt and the
    /// payload the client must act on.
    /// </summary>
    /// <param name="page">Where the payer was sent, by the name that its provider has for it. See <see cref="WaitsOn"/>.</param>
    public void RequireAction(
        Guid attemptId, string payload, DateTimeOffset now, string? provider = null, string? page = null)
    {
        Require(PaymentIntentStatus.Draft, PaymentIntentStatus.Pending);

        Status = PaymentIntentStatus.Pending;
        NextActionPayload = string.IsNullOrWhiteSpace(payload) ? null : payload.Trim();
        _attempts.Add(PaymentAttempt.Record(
            attemptId, _attempts.Count + 1, PaymentAttemptStatus.RequiresAction, now, provider, page));

        if (!string.IsNullOrWhiteSpace(provider) && !string.IsNullOrWhiteSpace(page))
        {
            SetGateway(GatewayReference.Create(provider, page));
        }

        Touch(now);
    }

    /// <summary>
    /// Whether this payment waits for somebody to pay on a page. One that was opened again waits on the page it was
    /// opened on last, so the end of an earlier one is not the end of the payment.
    /// </summary>
    public bool WaitsOn(string page) =>
        Status == PaymentIntentStatus.Pending && string.Equals(GatewayExternalReference, page, StringComparison.Ordinal);

    public void Authorize(
        Guid attemptId, GatewayReference gateway, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(gateway);
        Require(PaymentIntentStatus.Draft, PaymentIntentStatus.Pending);

        Status = PaymentIntentStatus.Authorized;
        SetGateway(gateway);
        AuthorizedAt = now;
        NextActionPayload = null;
        _attempts.Add(PaymentAttempt.Record(
            attemptId, _attempts.Count + 1, PaymentAttemptStatus.Succeeded, now,
            gateway.Provider, gateway.ExternalReference));
        Touch(now);

        RaiseDomainEvent(new PaymentAuthorizedDomainEvent
        {
            PaymentIntentId = Id,
            PayerUserId = PayerUserId,
            AmountMinorUnits = AmountMinorUnits,
            Currency = Currency,
            Provider = gateway.Provider,
            ExternalReference = gateway.ExternalReference,
            AuthorizedAt = now
        });
    }

    /// <summary>
    /// Takes the money.
    /// <para>
    /// Capturing less than was authorised is legitimate and common — a partial fulfilment — so the
    /// amount is a parameter rather than assumed. Capturing more than was authorised is not, and the
    /// aggregate refuses.
    /// </para>
    /// <para>
    /// Permitted directly from <c>Pending</c> as well as from <c>Authorized</c>, because several
    /// real-world methods have no separate authorisation step at all: a bank transfer and a mobile
    /// money push either happened or did not.
    /// </para>
    /// </summary>
    public void Capture(Money amount, DateTimeOffset now, GatewayReference? gateway = null)
    {
        EnsureCanCapture(amount);
        Take(amount, now, gateway, endedBefore: false);
    }

    /// <summary>
    /// Writes down money that the provider says it has taken, also for a payment that had failed, been stopped or run
    /// out here (1 Jan 2027).
    /// <para>
    /// Somebody can pay on a page that was still open, and the provider has their money then, whatever this says. Only a
    /// payment that says so as well can be given back.
    /// </para>
    /// </summary>
    public void ConfirmCapture(Money amount, DateTimeOffset now, GatewayReference? gateway = null)
    {
        var endedBefore = EndedUnpaid;

        if (endedBefore)
        {
            EnsureCovers(amount);
            TerminatedAt = null;
            FailureCode = null;
            FailureMessage = null;
        }
        else
        {
            EnsureCanCapture(amount);
        }

        Take(amount, now, gateway, endedBefore);
    }

    private void Take(Money amount, DateTimeOffset now, GatewayReference? gateway, bool endedBefore)
    {
        Status = PaymentIntentStatus.Captured;
        CapturedMinorUnits = amount.MinorUnits;
        CapturedAt = now;
        NextActionPayload = null;

        if (gateway is not null)
        {
            SetGateway(gateway);
        }

        Touch(now);

        RaiseDomainEvent(new PaymentCapturedDomainEvent
        {
            PaymentIntentId = Id,
            PayerUserId = PayerUserId,
            AccountId = AccountId,
            Purpose = Purpose,
            MethodKind = MethodKind,
            AmountMinorUnits = amount.MinorUnits,
            Currency = Currency,
            SubjectType = Subject?.SubjectType,
            SubjectId = Subject?.SubjectId,
            Provider = Gateway?.Provider,
            ExternalReference = Gateway?.ExternalReference,
            CountryCode = CountryCode,
            CapturedAt = now,
            EndedBefore = endedBefore,
            Exponent = Exponent,
            Payee = Payee,
            Description = Description
        });
    }

    /// <summary>
    /// Refuses a capture that this payment does not allow. Asked before a provider is told to take the money, because
    /// a provider does as it is told, and again when the capture is written down.
    /// </summary>
    public void EnsureCanCapture(Money amount)
    {
        Require(PaymentIntentStatus.Authorized, PaymentIntentStatus.Pending);
        EnsureCovers(amount);
    }

    private void EnsureCovers(Money amount)
    {
        ArgumentNullException.ThrowIfNull(amount);

        if (!string.Equals(amount.Currency, Currency, StringComparison.Ordinal))
        {
            throw new DomainException(
                $"A {amount.Currency} capture cannot settle a {Currency} intent.",
                FinancialErrorCodes.CurrencyMismatch);
        }

        if (amount.MinorUnits > AmountMinorUnits)
        {
            throw new DomainException(
                "A capture cannot exceed the authorised amount.",
                FinancialErrorCodes.PaymentCaptureFailed);
        }
    }

    /// <summary>
    /// Marks the payment reconciled against the provider's own record.
    /// <para>
    /// Deliberately a separate state from captured. Capture is what this platform believes;
    /// settlement is what the provider confirms, and the gap between them is exactly where a
    /// chargeback, a reversal or a fee adjustment lives.
    /// </para>
    /// </summary>
    public void Settle(DateTimeOffset now, string? externalStatus = null)
    {
        Require(PaymentIntentStatus.Captured);

        Status = PaymentIntentStatus.Settled;
        SettledAt = now;

        if (GatewayProvider is not null && !string.IsNullOrWhiteSpace(externalStatus))
        {
            GatewayExternalStatus = externalStatus.Trim();
        }

        Touch(now);
    }

    /// <summary>
    /// Ends a payment that did not go through. Refuses once captured: a card can be declined before another one pays, and
    /// the news of the first can come last.
    /// </summary>
    public void Fail(
        Guid attemptId,
        string? failureCode,
        string? failureMessage,
        bool isRetryable,
        DateTimeOffset now,
        string? provider = null)
    {
        if (IsTerminal)
        {
            return;
        }

        if (Status is PaymentIntentStatus.Captured or PaymentIntentStatus.Settled)
        {
            throw new DomainException(
                "A payment that was made does not fail afterwards.",
                FinancialErrorCodes.PaymentTransitionInvalid);
        }

        Status = PaymentIntentStatus.Failed;
        FailureCode = string.IsNullOrWhiteSpace(failureCode) ? null : failureCode.Trim();
        FailureMessage = string.IsNullOrWhiteSpace(failureMessage) ? null : failureMessage.Trim();
        TerminatedAt = now;
        NextActionPayload = null;
        _attempts.Add(PaymentAttempt.Record(
            attemptId, _attempts.Count + 1, PaymentAttemptStatus.Failed, now,
            provider, null, FailureCode, FailureMessage));
        Touch(now);

        RaiseDomainEvent(new PaymentFailedDomainEvent
        {
            PaymentIntentId = Id,
            PayerUserId = PayerUserId,
            AmountMinorUnits = AmountMinorUnits,
            Currency = Currency,
            FailureCode = FailureCode,
            FailureMessage = FailureMessage,
            IsRetryable = isRetryable,
            FailedAt = now
        });
    }

    /// <summary>
    /// Stops the intent before any money moved.
    /// <para>
    /// Refuses once captured. Cancelling a captured payment is a refund, and letting one method mean
    /// both would give the platform two names for an operation whose accounting is entirely
    /// different.
    /// </para>
    /// </summary>
    public void Cancel(DateTimeOffset now, bool expired = false)
    {
        if (IsTerminal)
        {
            return;
        }

        if (Status is PaymentIntentStatus.Captured or PaymentIntentStatus.Settled)
        {
            throw new DomainException(
                "A captured payment cannot be cancelled. Refund it.",
                FinancialErrorCodes.PaymentTransitionInvalid);
        }

        Status = expired ? PaymentIntentStatus.Expired : PaymentIntentStatus.Cancelled;
        TerminatedAt = now;
        NextActionPayload = null;
        Touch(now);

        RaiseDomainEvent(new PaymentCancelledDomainEvent
        {
            PaymentIntentId = Id,
            PayerUserId = PayerUserId,
            AmountMinorUnits = AmountMinorUnits,
            Currency = Currency,
            Expired = expired,
            CancelledAt = now
        });
    }

    /// <summary>
    /// Refuses a refund that this payment does not allow. Asked before a provider is told to send the money, because
    /// a provider does as it is told.
    /// <para>
    /// Another refund waits until the one before it is answered: nobody can say what is left of a payment while part
    /// of it may be on its way.
    /// </para>
    /// </summary>
    public void EnsureCanRefund(Money amount)
    {
        RequireRefundable(amount);

        if (RefundUnderWay is { } underWay)
        {
            var waiting = Money.FromMinorUnits(underWay.AmountMinorUnits, Currency, Exponent);

            throw new DomainException(
                $"A refund of {waiting} from this payment has not been answered by its provider yet. "
                + "Try that one again first.",
                FinancialErrorCodes.RefundUnderWay);
        }
    }

    /// <summary>Writes down a refund that the provider is about to be asked for. No money has moved.</summary>
    public RefundRecord BeginRefund(
        Guid refundId,
        Money amount,
        RefundReason reason,
        DateTimeOffset now,
        Guid? issuedByUserId = null,
        string? note = null)
    {
        EnsureCanRefund(amount);

        var record = RefundRecord.Create(
            refundId, amount.MinorUnits, reason, now, RefundStatus.Pending, note, issuedByUserId);

        _refunds.Add(record);
        Touch(now);

        return record;
    }

    /// <summary>The provider made the refund it was asked for.</summary>
    public RefundRecord CompleteRefund(
        Guid refundId, DateTimeOffset now, string? externalReference = null, Guid? payeeUserId = null)
    {
        var record = Waiting(refundId);

        RequireRefundable(Money.FromMinorUnits(record.AmountMinorUnits, Currency, Exponent));
        record.Succeed(now, externalReference);
        GiveBack(record, now, payeeUserId);

        return record;
    }

    /// <summary>The provider refused. The money is still here, and another refund can be asked for.</summary>
    public void FailRefund(Guid refundId, DateTimeOffset now)
    {
        Waiting(refundId).Fail();
        Touch(now);
    }

    /// <summary>The provider is asked once more for a refund that it has not answered for some time.</summary>
    public void AskAgainForRefund(Guid refundId, DateTimeOffset now)
    {
        Waiting(refundId).AskAgain(now);
        Touch(now);
    }

    /// <summary>
    /// Returns money that its provider has given back already, in whole or in part.
    /// <para>
    /// The intent moves to <c>Refunded</c> only when everything captured has gone back; a partial
    /// refund leaves it captured or settled, because it is still a payment that happened.
    /// </para>
    /// </summary>
    public RefundRecord Refund(
        Guid refundId,
        Money amount,
        RefundReason reason,
        DateTimeOffset now,
        Guid? issuedByUserId = null,
        string? note = null,
        string? externalReference = null,
        Guid? payeeUserId = null)
    {
        RequireRefundable(amount);

        var record = RefundRecord.Create(
            refundId, amount.MinorUnits, reason, now,
            note: note, issuedByUserId: issuedByUserId, externalReference: externalReference);

        _refunds.Add(record);
        GiveBack(record, now, payeeUserId);

        return record;
    }

    /// <summary>Counts money that has gone back, and tells whoever has to know.</summary>
    private void GiveBack(RefundRecord record, DateTimeOffset now, Guid? payeeUserId)
    {
        RefundedMinorUnits += record.AmountMinorUnits;

        var isFull = RefundedMinorUnits >= CapturedMinorUnits;

        if (isFull)
        {
            Status = PaymentIntentStatus.Refunded;
            TerminatedAt = now;
        }

        Touch(now);

        RaiseDomainEvent(new RefundIssuedDomainEvent
        {
            RefundId = RefundId.From(record.RefundId),
            PaymentIntentId = Id,
            PayerUserId = PayerUserId,
            AmountMinorUnits = record.AmountMinorUnits,
            Currency = Currency,
            IsFullRefund = isFull,
            Reason = record.Reason,
            SubjectType = Subject?.SubjectType,
            SubjectId = Subject?.SubjectId,
            IssuedAt = now,
            PayeeUserId = payeeUserId,
            PayeeOrganizationId = PayeeOrganizationId,
            Purpose = Purpose,
            Exponent = Exponent,
            Description = Description,
            IssuedByUserId = record.IssuedByUserId
        });
    }

    /// <summary>Whether a sum can go back at all: the money was taken, and that much of it is still here.</summary>
    private void RequireRefundable(Money amount)
    {
        ArgumentNullException.ThrowIfNull(amount);

        if (Status is not (PaymentIntentStatus.Captured or PaymentIntentStatus.Settled))
        {
            throw new DomainException(
                "Only a captured payment can be refunded.",
                FinancialErrorCodes.RefundNotAllowed);
        }

        if (!string.Equals(amount.Currency, Currency, StringComparison.Ordinal))
        {
            throw new DomainException(
                $"A {Currency} payment cannot be refunded in {amount.Currency}.",
                FinancialErrorCodes.CurrencyMismatch);
        }

        if (amount.MinorUnits > CapturedMinorUnits - RefundedMinorUnits)
        {
            throw new DomainException(
                "That refund is larger than what remains of the captured amount.",
                FinancialErrorCodes.RefundExceedsCaptured);
        }
    }

    private RefundRecord Waiting(Guid refundId) =>
        RefundUnderWay is { } underWay && underWay.RefundId == refundId
            ? underWay
            : throw new DomainException(
                "That refund has been answered already.", FinancialErrorCodes.RefundNotAllowed);

    /// <summary>Whether the intent has lapsed without anybody finishing it.</summary>
    public bool HasExpired(DateTimeOffset now) =>
        !IsTerminal
        && Status is PaymentIntentStatus.Draft or PaymentIntentStatus.Pending
        && now >= ExpiresAt;

    public void SetCreated(DateTimeOffset timestamp, string? userId)
    {
        CreatedAt = timestamp;
        CreatedBy = userId;
    }

    public void SetModified(DateTimeOffset timestamp, string? userId)
    {
        ModifiedAt = timestamp;
        ModifiedBy = userId;
    }

    private void SetGateway(GatewayReference gateway)
    {
        GatewayProvider = gateway.Provider;
        GatewayExternalReference = gateway.ExternalReference;
        GatewayExternalStatus = gateway.ExternalStatus;
    }

    private void Require(params PaymentIntentStatus[] allowed)
    {
        if (Array.IndexOf(allowed, Status) < 0)
        {
            throw new DomainException(
                $"A payment intent in '{Status}' cannot make that transition. "
                + $"Expected one of: {string.Join(", ", allowed)}.",
                FinancialErrorCodes.PaymentTransitionInvalid);
        }
    }

    private void Touch(DateTimeOffset now)
    {
        Revision++;
        ModifiedAt = now;
    }
}
