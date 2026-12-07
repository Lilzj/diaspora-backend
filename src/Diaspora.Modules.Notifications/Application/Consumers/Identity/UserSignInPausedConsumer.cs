using System.Globalization;
using Diaspora.Contracts.Identity.V1.Events;
using Diaspora.Modules.Notifications.Application.Dispatch;
using Diaspora.SharedKernel.Identity;

namespace Diaspora.Modules.Notifications.Application.Consumers.Identity;

/// <summary>
/// Signing in to a member's account was paused after repeated wrong passwords (7 Dec 2026).
/// <para>
/// The sign-in screen gives every refusal one answer, so this notice is the only place the owner
/// learns it happened: why their right password is being refused if it was them, and that somebody
/// is guessing it if it was not. The rule makes it Critical, so it reaches email whatever the
/// member's settings say.
/// </para>
/// </summary>
public sealed class UserSignInPausedConsumer : ModuleEventConsumer<UserSignInPausedIntegrationEvent>
{
    public UserSignInPausedConsumer(INotificationDispatcher dispatcher) : base(dispatcher) { }

    protected override string SourceModule => "Identity";

    protected override IEnumerable<NotificationTrigger> Translate(
        UserSignInPausedIntegrationEvent integrationEvent)
    {
        // Both ends come from the same clock, so this is the configured length, not a guess at it.
        var minutes = Math.Max(
            1, (int)Math.Ceiling((integrationEvent.PausedUntil - integrationEvent.PausedAt).TotalMinutes));

        var values = Values();
        values["attempts"] = integrationEvent.FailedAttempts.ToString(CultureInfo.InvariantCulture);
        values["duration"] = minutes == 1
            ? "1 minute"
            : string.Create(CultureInfo.InvariantCulture, $"{minutes} minutes");

        yield return Trigger(
            UserId.From(integrationEvent.UserId),
            "member",
            integrationEvent.PausedAt,
            values,
            subjectType: "account",
            subjectId: integrationEvent.UserId.ToString());
    }
}
