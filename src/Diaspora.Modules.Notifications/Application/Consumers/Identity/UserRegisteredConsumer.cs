using Diaspora.Contracts.Identity.V1.Events;
using Diaspora.Modules.Notifications.Application.Dispatch;
using Diaspora.Modules.Notifications.Domain.Preferences;
using Diaspora.Modules.Notifications.Domain.Errors;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.SharedKernel.Identity;

namespace Diaspora.Modules.Notifications.Application.Consumers.Identity;

/// <summary>
/// Somebody joined.
/// <para>
/// <b>Two things happen, and only one of them is a message.</b> The welcome is an ordinary trigger.
/// The other is the one place this module writes a preference record on somebody's behalf: the
/// registration event carries a preferred language, and capturing it now is the difference between a
/// member's first notification arriving in their language and arriving in English with a settings
/// screen they have not found yet.
/// </para>
/// <para>
/// The record is created only if none exists, so a replayed event — which at-least-once delivery
/// guarantees — cannot overwrite a language the member has since chosen for themselves.
/// </para>
/// <para>
/// <b>What they answered about news by email is kept even then (23 Dec 2026).</b> This arrives after the
/// account exists, and the app saves a time zone on the first sign-in, so the record can be there first. A
/// choice they have made in the settings since is the later one and stands.
/// </para>
/// <para>
/// <b>Nor for a member who has since been erased (21 Dec 2026).</b> The welcome already stops at the
/// dispatcher, which refuses an erased member; the record did not, so a registration event delivered
/// again after the erasure would have created a settings row for somebody the platform no longer holds
/// anything about.
/// </para>
/// </summary>
public sealed class UserRegisteredConsumer : ModuleEventConsumer<UserRegisteredIntegrationEvent>
{
    private readonly INotificationPreferenceRepository _preferences;
    private readonly IErasedMemberCheck _erased;

    public UserRegisteredConsumer(
        INotificationDispatcher dispatcher,
        INotificationPreferenceRepository preferences,
        IErasedMemberCheck erased)
        : base(dispatcher)
    {
        _preferences = preferences;
        _erased = erased;
    }

    protected override string SourceModule => "Identity";

    protected override IEnumerable<NotificationTrigger> Translate(
        UserRegisteredIntegrationEvent integrationEvent)
    {
        var values = Values();
        values["fullName"] = integrationEvent.FullName;
        values["countryOfResidence"] = integrationEvent.CountryOfResidence;
        values["nationality"] = integrationEvent.Nationality;

        yield return Trigger(
            UserId.From(integrationEvent.UserId),
            "member",
            integrationEvent.OccurredAt,
            values,
            subjectType: "account",
            subjectId: integrationEvent.UserId.ToString());
    }

    protected override async Task HandleAsync(
        UserRegisteredIntegrationEvent integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        await SeedPreferenceAsync(integrationEvent, cancellationToken);
        await base.HandleAsync(integrationEvent, cancellationToken);
    }

    private async Task SeedPreferenceAsync(
        UserRegisteredIntegrationEvent integrationEvent, CancellationToken cancellationToken)
    {
        var userId = UserId.From(integrationEvent.UserId);

        if (await _erased.IsErasedAsync(integrationEvent.UserId, cancellationToken))
        {
            return;
        }

        if (await _preferences.FindAsync(userId, cancellationToken) is { } existing)
        {
            if (integrationEvent.AllowsMarketing is { } answer && existing.MarketingChosenAt is null)
            {
                existing.SetMarketing(
                    answer, NotificationPreference.MarketingPlaces.SignUp, integrationEvent.OccurredAt);

                _preferences.Update(existing);
            }

            return;
        }

        var preference = NotificationPreference.CreateDefault(
            Domain.Identifiers.NotificationPreferenceId.From(Guid.NewGuid()),
            userId,
            integrationEvent.OccurredAt,
            integrationEvent.PreferredLanguage);

        // A language the runtime does not recognise leaves the default in place rather than failing
        // registration's downstream handler. The member can set it themselves, and will be told in
        // English until they do — which is far better than not being told.
        if (preference.SetLanguage(integrationEvent.PreferredLanguage).IsFailure)
        {
            _ = NotificationErrors.LanguageUnsupported;
        }

        if (integrationEvent.AllowsMarketing is { } marketing)
        {
            preference.SetMarketing(
                marketing, NotificationPreference.MarketingPlaces.SignUp, integrationEvent.OccurredAt);
        }

        await _preferences.AddAsync(preference, cancellationToken);
    }
}
