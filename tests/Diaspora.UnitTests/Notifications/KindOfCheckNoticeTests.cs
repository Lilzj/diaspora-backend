using Diaspora.Application.Abstractions;
using Diaspora.Contracts.Events;
using Diaspora.Contracts.Trust.V1.Events;
using Diaspora.Modules.Notifications.Application.Consumers;
using Diaspora.Modules.Notifications.Application.Consumers.Trust;
using Diaspora.Modules.Notifications.Application.Dispatch;
using Diaspora.Modules.Trust.Domain;
using FluentAssertions;
using NSubstitute;
using Xunit;

namespace Diaspora.UnitTests.Notifications;

/// <summary>
/// What a check is called when it is refused, withdrawn or has run out, and when the reviewer wants more — 24 Dec 2026.
/// <para>
/// Each of the four printed Trust's own name for the kind, so a landlord would have read "Your HousingListing
/// verification was not approved". The name always stands inside a sentence.
/// </para>
/// </summary>
public sealed class KindOfCheckNoticeTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 9, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("Diaspora", "Diaspora")]
    [InlineData("Identity", "identity")]
    [InlineData("Country", "country residency")]
    [InlineData("Organization", "organisation")]
    [InlineData("CommunityGuide", "community guide")]
    [InlineData("HousingListing", "housing listing")]
    [InlineData("MarketplaceListing", "marketplace listing")]
    public async Task Each_notice_names_the_check_in_words(string kind, string words) =>
        (await NamedAsync(kind)).Should().Equal(words, words, words, words);

    /// <summary>Asked of Trust's own list, so a kind that is added there is held to this from that day.</summary>
    [Fact]
    public async Task No_kind_is_printed_by_its_name_in_the_code()
    {
        foreach (var kind in Enum.GetNames<VerificationType>().Except(["Diaspora"]))
        {
            (await NamedAsync(kind)).Should().OnlyContain(words => !words.Any(char.IsUpper), "of {0}", kind);
        }
    }

    /// <summary>What each of the four calls the check: refused, withdrawn, run out, and more is wanted.</summary>
    private static async Task<string[]> NamedAsync(string kind) =>
    [
        await NamedAsync(
            dispatcher => new VerificationRejectedConsumer(dispatcher),
            new VerificationRejectedIntegrationEvent
            {
                VerificationId = Guid.NewGuid(),
                UserId = Guid.NewGuid(),
                VerificationType = kind,
                ReasonCode = "ILLEGIBLE_DOCUMENT",
                RejectedAt = Now
            }),
        await NamedAsync(
            dispatcher => new VerificationRevokedConsumer(dispatcher),
            new VerificationRevokedIntegrationEvent
            {
                VerificationId = Guid.NewGuid(),
                UserId = Guid.NewGuid(),
                VerificationType = kind,
                Reason = "The register has struck it off.",
                RevokedAt = Now
            }),
        await NamedAsync(
            dispatcher => new VerificationExpiredConsumer(dispatcher),
            new VerificationExpiredIntegrationEvent
            {
                VerificationId = Guid.NewGuid(),
                UserId = Guid.NewGuid(),
                VerificationType = kind,
                ExpiredAt = Now
            }),
        await NamedAsync(
            dispatcher => new VerificationMoreInformationConsumer(dispatcher),
            new VerificationMoreInformationRequestedIntegrationEvent
            {
                VerificationId = Guid.NewGuid(),
                UserId = Guid.NewGuid(),
                VerificationType = kind,
                Details = "Please send the last page.",
                RequestedAt = Now
            })
    ];

    private static async Task<string> NamedAsync<TEvent>(
        Func<INotificationDispatcher, ModuleEventConsumer<TEvent>> consumer, TEvent fact)
        where TEvent : IIntegrationEvent
    {
        var sent = new List<NotificationTrigger>();
        var dispatcher = Substitute.For<INotificationDispatcher>();
        await dispatcher.DispatchAsync(Arg.Do<NotificationTrigger>(sent.Add), Arg.Any<CancellationToken>());

        await consumer(dispatcher).Handle(new IntegrationEventNotification<TEvent>(fact), CancellationToken.None);

        return sent.Should().ContainSingle().Subject.Values["verificationtype"].Should().BeOfType<string>().Subject;
    }
}
