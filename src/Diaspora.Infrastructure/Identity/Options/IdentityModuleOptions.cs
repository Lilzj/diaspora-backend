using System.ComponentModel.DataAnnotations;

namespace Diaspora.Infrastructure.Identity.Options;

/// <summary>
/// Identity settings that do not belong to a more specific options class.
/// </summary>
public sealed class IdentityModuleOptions
{
    public const string SectionName = "Identity";

    /// <summary>
    /// Devices a member may register. Reaching it never blocks a sign-in; the session is
    /// simply created without a device record.
    /// </summary>
    [Range(1, 100)]
    public int MaxDevicesPerUser { get; set; } = 10;

    /// <summary>
    /// Writes generated one-time codes to the application log.
    /// <para>
    /// Development only. The startup validator refuses to start outside Development with
    /// this enabled — a log containing live OTP codes is a credential store nobody is
    /// treating as one.
    /// </para>
    /// </summary>
    public bool LogOtpCodesForDevelopment { get; set; }

    /// <summary>
    /// Says when a newly registered device is one other accounts already use, as a count (D-13).
    /// Financial then holds the member's points for review, and Creator their referral.
    /// <para>
    /// Off until the privacy notice says the platform does this. Turned on, it announces devices
    /// registered from then on; it does not look back.
    /// </para>
    /// </summary>
    public bool EnableSharedDeviceSignal { get; set; }

    /// <summary>
    /// Reinstates suspended members whose suspension's end date has passed (7 Nov 2026: nothing did,
    /// so a suspension "until 21 November" lasted until somebody remembered).
    /// </summary>
    public bool EnableSuspensionExpirySweep { get; set; } = true;

    /// <summary>
    /// How often the sweep looks. A member reinstated up to this late is the cost of letting the
    /// database sleep; production sets an hour.
    /// </summary>
    [Range(1, 1440)]
    public int SuspensionExpirySweepMinutes { get; set; } = 15;

    /// <summary>
    /// How long a step-up grant lasts (BSEC-007). Five minutes.
    /// <para>
    /// <b>Short because the grant is the control.</b> Inside the window every request in the
    /// grant's scope proceeds on the token alone, so the window is exactly the time a stolen
    /// session would have if it were the one that answered the challenge. Five minutes covers a
    /// member reading a code off their phone, choosing a destination and confirming an amount,
    /// with room for a mistyped code; it does not cover walking away from an unlocked phone.
    /// </para>
    /// <para>
    /// The ceiling is an hour, not a day. A grant measured in hours is a second password with a
    /// shorter life, and the member would stop connecting the code they typed to the payment it
    /// authorised — which is the property that makes a phished code noticeable.
    /// </para>
    /// </summary>
    [Range(1, 60)]
    public int StepUpGrantMinutes { get; set; } = 5;

    /// <summary>
    /// How long an account waits, hidden, between the member asking for it to be deleted and its
    /// erasure (owner's decision, 21 Dec 2026). Signing in during the wait cancels the deletion. A
    /// change applies to requests made after it: an account already waiting keeps its date.
    /// </summary>
    [Range(1, 365)]
    public int AccountDeletionWaitDays { get; set; } = 30;

    /// <summary>
    /// How far an erasure moves back when it comes due while something still has to be settled first,
    /// such as money in a wallet. The account stays hidden, and the member is emailed what is left
    /// each time; a deletion is never dropped quietly.
    /// </summary>
    [Range(1, 90)]
    public int AccountDeletionPostponeDays { get; set; } = 7;

    /// <summary>
    /// Erases accounts whose deletion has come due. Off only where something else drives it: the test
    /// host runs it by hand.
    /// </summary>
    public bool EnableAccountErasureSweep { get; set; } = true;

    /// <summary>
    /// How often the erasure sweep looks. An account erased up to this late is the cost of letting the
    /// database sleep, against a wait counted in days.
    /// </summary>
    [Range(5, 1440)]
    public int AccountErasureSweepMinutes { get; set; } = 60;
}
