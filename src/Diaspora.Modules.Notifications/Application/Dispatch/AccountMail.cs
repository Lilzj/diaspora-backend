namespace Diaspora.Modules.Notifications.Application.Dispatch;

/// <summary>
/// Messages that reach a member's mailbox even though email is switched off.
/// <para>
/// <b>Why this exists (7 Oct 2026).</b> Email starts off for every new member, on purpose: nobody
/// who has just signed up asked for mail. But the result of a verification is the answer to a
/// request the member made themselves, often after days of waiting, and an approval that only
/// reached the inbox of an app the member was locked out of was not an answer. The owner decided
/// verification results go by email.
/// </para>
/// <para>
/// <b>Narrow on purpose.</b> This passes only the general email switch. A member who muted the
/// Verification category, or turned on Do Not Disturb, made a specific choice and is still
/// respected; quiet hours still defer. Revocation is not listed because it is Critical, which
/// already overrides every switch. Somebody who used the unsubscribe link in one of these emails gets
/// none of them, and no Critical one of that kind either (owner, 23 Dec 2026).
/// </para>
/// </summary>
public static class AccountMail
{
    private static readonly HashSet<string> RuleKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        // The welcome, for somebody who signs up and does not come back. Until 24 Dec 2026 it passed the switch
        // only because nobody's settings are saved yet when it is written.
        "platform.welcome",
        "trust.verification.approved",
        // The same answer, in the words for a check on the member (23 Dec 2026).
        "trust.verification.member-verified",
        // Part of a check was approved (23 Dec 2026). It asks for the rest, so it must be read.
        "trust.verification.approved-in-part",
        "trust.verification.rejected",
        "trust.verification.expired",
        // A reviewer asking for more (7 Nov 2026): without it the verification waits forever.
        "trust.verification.more-information",
        // Content put back after a moderation decision (7 Nov 2026). The takedown was Critical and
        // reached email; the owner hears it was undone the same way.
        "moderation.case.restored",
        // Staff decisions about a member's money (7 Nov 2026): a freeze or closure of their wallet,
        // money taken back from it by a refund, and the answer to a refund they asked for. Each is
        // something the member has to know and may need to appeal, so it reaches their mailbox.
        "billing.wallet.status",
        "billing.refund.payee",
        "billing.refund-request.decided",
        // Somebody wants back what they paid this member (1 Jan 2027). Diaspora decides if the member does nothing.
        "billing.direct-payment.asked-back",
        // The same three, when it is the money of an organisation that this member runs (1 Jan 2027).
        "billing.organization-wallet.asked-back",
        "billing.organization-wallet.taken-back",
        "billing.organization-wallet.status",
        // Being asked to take over an organisation (22 Dec 2026) or a community (23 Dec 2026). The offer
        // runs out, and whoever made it may be unable to leave until somebody says yes.
        "organizations.ownership.offered",
        "communities.ownership.offered",
        // The creator programme's own check (23 Dec 2026), for the reason that the identity check is here: the
        // answer to something the creator asked for, or something they have to do before there can be one.
        "creator.verification.approved",
        "creator.verification.refused",
        "creator.verification.refused-without-appeal",
        "creator.verification.appeal-refused",
        "creator.verification.more-information",
        "creator.verification.more-information-by-date",
        "creator.verification.suspended",
        "creator.verification.ended",
    };

    /// <summary>Whether a rule's email ignores the member's general email switch.</summary>
    public static bool Covers(string ruleKey) => RuleKeys.Contains(ruleKey);
}
