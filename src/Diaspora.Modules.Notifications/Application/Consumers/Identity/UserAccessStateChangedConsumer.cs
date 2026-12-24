using Diaspora.Contracts.Identity.V1.Events;
using Diaspora.Modules.Notifications.Application.Dispatch;
using Diaspora.Modules.Notifications.Realtime;
using Diaspora.SharedKernel.Identity;
using Diaspora.SharedKernel.Text;

namespace Diaspora.Modules.Notifications.Application.Consumers.Identity;

/// <summary>
/// An account was suspended, disabled, restricted or reinstated.
/// <para>
/// <b>The archetypal Critical message, and the reason Critical exists.</b> A member whose account
/// has just been restricted must be told, whatever their quiet hours say, whatever they have muted,
/// and whether or not they have any channel switched on — because the alternative is discovering it
/// when something they were relying on stops working, with no explanation and no route to appeal.
/// </para>
/// <para>
/// The urgency is not decided here. It is a property of the rule, which sets Critical for this
/// event, and an operator can see that in a row rather than having to read this file.
/// </para>
/// </summary>
public sealed class UserAccessStateChangedConsumer
    : ModuleEventConsumer<UserAccessStateChangedIntegrationEvent>
{
    /// <summary>
    /// A check that moved a member up or down (23 Dec 2026). A restriction and the end of one go to "member",
    /// whose rule tells every one of them however close together they come.
    /// </summary>
    public const string Progress = "member-progress";

    private readonly AccessStateRealtimeRelay _realtime;

    public UserAccessStateChangedConsumer(INotificationDispatcher dispatcher, AccessStateRealtimeRelay realtime)
        : base(dispatcher) => _realtime = realtime;

    /// <summary>
    /// The open app hears first (14 Oct 2026, see <see cref="AccessStateRealtimeRelay"/>), then the
    /// notification is rendered as before.
    /// </summary>
    protected override async Task HandleAsync(
        UserAccessStateChangedIntegrationEvent integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        // An erasure closes the account on its way out (21 Dec 2026). The closure notice would tell the
        // member to appeal a deletion they asked for, at an address that is no longer theirs, and no
        // app is left signed in to hear the frame.
        if (string.Equals(
                integrationEvent.Reason,
                UserAccessStateChangedIntegrationEvent.AccountErasedReason,
                StringComparison.Ordinal))
        {
            return;
        }

        await _realtime.SendAsync(integrationEvent, cancellationToken);
        await base.HandleAsync(integrationEvent, cancellationToken);
    }

    protected override string SourceModule => "Identity";

    protected override IEnumerable<NotificationTrigger> Translate(
        UserAccessStateChangedIntegrationEvent integrationEvent)
    {
        if (IsTheirOwnStep(integrationEvent.Reason))
        {
            yield break;
        }

        var wasRestricted = IsRestricted(integrationEvent.FromState);
        var isRestricted = IsRestricted(integrationEvent.ToState);
        var state = StateOfAccount.InWords(integrationEvent.ToState);

        var values = Values();
        values["previousState"] = StateOfAccount.InWords(integrationEvent.FromState);

        // Somebody who is let back in reads that first. "Now verified" would not say that it is over.
        values["currentState"] = wasRestricted && !isRestricted ? $"open again, and {state}" : state;
        values["reason"] = integrationEvent.Reason;
        values["changedAt"] = integrationEvent.OccurredAt;

        // The reason staff gave, and when it ends, in the words the member reads (7 Nov 2026).
        values["reasontext"] = string.IsNullOrWhiteSpace(integrationEvent.Note)
            ? string.Empty
            : $"The reason Diaspora gave: {integrationEvent.Note.Trim().TrimEnd('.')}. ";
        values["untiltext"] = integrationEvent.Until is { } until
            ? $"It ends on {DateWords.Date(DateOnly.FromDateTime(until.UtcDateTime))}. "
            : string.Empty;
        values["nextsteps"] = integrationEvent.ToState is "Suspended" or "Disabled"
            ? "If you think this is a mistake, open Diaspora and appeal from the screen you see."
            : string.Empty;

        yield return Trigger(
            UserId.From(integrationEvent.UserId),
            wasRestricted || isRestricted ? "member" : Progress,
            integrationEvent.OccurredAt,
            values,
            subjectType: "account",
            subjectId: integrationEvent.UserId.ToString());
    }

    /// <summary>
    /// Signing up, confirming a phone number, sending in what a check needs. A member has just done it, in the
    /// app, and is not told of it (owner, 24 Dec 2026). The welcome goes out by its own rule, and so does the
    /// notice that a number is confirmed.
    /// </summary>
    private static bool IsTheirOwnStep(string reason) =>
        reason is "Registration" or "PhoneVerified" or "VerificationRequested";

    /// <summary>What the account calls a restricted state, by the names the fact carries.</summary>
    private static bool IsRestricted(string state) => state is "Suspended" or "Locked" or "Disabled";
}
