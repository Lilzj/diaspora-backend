using Diaspora.Contracts.Financial.V1.Events;
using Diaspora.Modules.Financial.Application.EventHandlers;
using Diaspora.Modules.Financial.Contracts.V1.Responses;
using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Financial.Domain.Payments;
using Diaspora.Modules.Financial.Domain.ValueObjects;
using Diaspora.Modules.Financial.Extensibility.Organizations;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;

namespace Diaspora.Modules.Financial.Application.Services;

/// <summary>
/// The two sides of a payment from one member to another, when one of them can be an organization (1 Jan 2027).
/// <para>
/// A payment to an organization is as much theirs to read and to give back as anybody's who may see its money. Each of
/// them is told about it as well, because there is no one person that it went to.
/// </para>
/// </summary>
public sealed class PaymentParties
{
    private readonly IOrganizationMoneyAuthority _organizations;
    private readonly IMemberProfileService _members;
    private readonly FinancialIntegrationEventRelay _relay;

    public PaymentParties(
        IOrganizationMoneyAuthority organizations,
        IMemberProfileService members,
        FinancialIntegrationEventRelay relay)
    {
        _organizations = organizations;
        _members = members;
        _relay = relay;
    }

    /// <summary>Whether somebody was paid, or may act for the organization that was.</summary>
    public async Task<bool> WasPaidAsync(PaymentIntent intent, Guid userId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(intent);

        return intent.WentTo(userId)
            || (intent.PayeeOrganizationId is { } organization
                && await _organizations.FindAsync(organization, userId, cancellationToken) is not null);
    }

    /// <summary>Whether somebody is on either side of it, so that it is not for them to decide about.</summary>
    public async Task<bool> IsBetweenAsync(PaymentIntent intent, Guid userId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(intent);

        return intent.IsBetween(userId) || await WasPaidAsync(intent, userId, cancellationToken);
    }

    /// <summary>
    /// Whether somebody who runs an organization would give back to themselves what they paid it. Somebody else who runs it
    /// does that, unless they may take its money out anyway.
    /// </summary>
    public async Task<bool> WouldPayThemselvesAsync(
        PaymentIntent intent, Guid userId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(intent);

        return intent.PayerUserId == userId
            && intent.PayeeOrganizationId is { } organization
            && await _organizations.FindAsync(organization, userId, cancellationToken) is not { MayTakeOut: true };
    }

    /// <summary>The other side of each payment, as one reader sees it. One whose name cannot be told is left out.</summary>
    public async Task<IReadOnlyDictionary<Guid, PaymentPartyResponse>> FindOthersAsync(
        IReadOnlyCollection<PaymentIntent> intents, Guid reader, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(intents);

        var people = await FindPeopleAsync(
            [.. intents.Select(intent => PersonAcross(intent, reader)).OfType<Guid>()], cancellationToken);

        var organizations = await _organizations.FindNamesAsync(
            [.. intents.Select(intent => OrganizationAcross(intent, reader)).OfType<Guid>().Distinct()],
            cancellationToken);

        var found = new Dictionary<Guid, PaymentPartyResponse>();

        foreach (var intent in intents)
        {
            if (PersonAcross(intent, reader) is { } person && people.TryGetValue(person, out var member))
            {
                found[intent.Id.Value] = member;
            }
            else if (OrganizationAcross(intent, reader) is { } organization
                && organizations.TryGetValue(organization, out var name))
            {
                found[intent.Id.Value] = new PaymentPartyResponse
                {
                    OrganizationId = organization, Name = name, IsErased = false
                };
            }
        }

        return found;
    }

    /// <summary>Members by name. One whose name cannot be told is left out.</summary>
    public async Task<IReadOnlyDictionary<Guid, PaymentPartyResponse>> FindPeopleAsync(
        IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(userIds);

        var members = await _members.ResolveAsync(
            [.. userIds.Distinct().Select(UserId.From)], cancellationToken);

        return members.ToDictionary(
            member => member.Key,
            member => new PaymentPartyResponse
            {
                UserId = member.Key, Name = member.Value.DisplayName, IsErased = member.Value.IsErased
            });
    }

    /// <summary>
    /// Tells everybody who may see an organization's money what happened to it, but not whoever did it. One notice each, so
    /// that who runs an organization is on no list that other modules read.
    /// </summary>
    public async Task TellOrganizationAsync(
        Guid organizationId, OrganizationMoneyNews news, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(news);

        var names = await _organizations.FindNamesAsync([organizationId], cancellationToken);

        if (!names.TryGetValue(organizationId, out var name))
        {
            return;
        }

        var people = await _organizations.FindPeopleAsync(organizationId, cancellationToken);

        foreach (var person in people)
        {
            if (person == news.DoneBy)
            {
                continue;
            }

            await _relay.PublishAsync(
                new OrganizationWalletNoticeIntegrationEvent
                {
                    OrganizationId = organizationId,
                    OrganizationName = name,
                    RecipientUserId = person,
                    Kind = news.Kind,
                    SubjectId = news.SubjectId,
                    PaymentIntentId = news.PaymentIntentId,
                    AmountMinorUnits = news.Amount?.MinorUnits,
                    Currency = news.Currency ?? news.Amount?.Currency,
                    Exponent = news.Amount?.Exponent,
                    Text = news.Text,
                    HappenedAt = news.HappenedAt
                },
                cancellationToken);
        }
    }

    /// <summary>Whoever paid, for anybody else. An organization has no name here, whoever asks.</summary>
    private static Guid? PersonAcross(PaymentIntent intent, Guid reader) =>
        intent.PayerUserId != reader
            ? intent.PayerUserId
            : intent.Payee is { OwnerType: FinancialAccountType.Personal } payee ? payee.OwnerId : null;

    private static Guid? OrganizationAcross(PaymentIntent intent, Guid reader) =>
        intent.PayerUserId == reader ? intent.PayeeOrganizationId : null;
}

/// <summary>Something that happened to an organization's money.</summary>
/// <param name="Kind">One of <see cref="OrganizationWalletNoticeKinds"/>.</param>
/// <param name="SubjectId">What it is about: the payment, the refund of one, the taking out or the wallet.</param>
/// <param name="Amount">How much, or null when it is about the wallet itself.</param>
/// <param name="Text">What had been paid for, or why the wallet was frozen.</param>
/// <param name="DoneBy">The one person who knows already.</param>
public sealed record OrganizationMoneyNews(
    string Kind, Guid SubjectId, Money? Amount, string? Text, DateTimeOffset HappenedAt, Guid? DoneBy = null)
{
    /// <summary>The payment, when there is one.</summary>
    public Guid? PaymentIntentId { get; init; }

    /// <summary>The wallet's currency, when there is no amount that says it.</summary>
    public string? Currency { get; init; }
}
