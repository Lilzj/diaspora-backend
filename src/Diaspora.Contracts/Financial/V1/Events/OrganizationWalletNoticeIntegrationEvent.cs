using Diaspora.Contracts.Events;

namespace Diaspora.Contracts.Financial.V1.Events;

/// <summary>
/// Something happened to an organization's money, addressed to one of the people who may see it (1 Jan 2027). One is
/// published for each of them.
/// <para>
/// <b>Only Notifications may consume it, and it does not say who did it.</b> Who runs an organization is for its own pages,
/// and so is who paid it: they say so to whoever opens them.
/// </para>
/// </summary>
public sealed record OrganizationWalletNoticeIntegrationEvent : IntegrationEvent
{
    public required Guid OrganizationId { get; init; }

    public required string OrganizationName { get; init; }

    public required Guid RecipientUserId { get; init; }

    /// <summary>One of <see cref="OrganizationWalletNoticeKinds"/>.</summary>
    public required string Kind { get; init; }

    /// <summary>What it is about: a payment, a part of one that went back, a taking out or the wallet.</summary>
    public required Guid SubjectId { get; init; }

    /// <summary>The payment that there is to open. Null when it is about none.</summary>
    public Guid? PaymentIntentId { get; init; }

    /// <summary>How much. Null when it is about the wallet itself.</summary>
    public long? AmountMinorUnits { get; init; }

    public string? Currency { get; init; }

    /// <summary>How many digits of the amount are behind the point.</summary>
    public int? Exponent { get; init; }

    /// <summary>What had been paid for, or why the wallet was frozen.</summary>
    public string? Text { get; init; }

    public required DateTimeOffset HappenedAt { get; init; }
}

/// <summary>What can happen to an organization's money.</summary>
public static class OrganizationWalletNoticeKinds
{
    /// <summary>Somebody paid it.</summary>
    public const string Received = "Received";

    /// <summary>Somebody who paid it asks for the money back.</summary>
    public const string AskedBack = "AskedBack";

    /// <summary>Staff turned such a request down.</summary>
    public const string Kept = "Kept";

    /// <summary>One of the people who run it gave a payment back.</summary>
    public const string GivenBack = "GivenBack";

    /// <summary>Staff had a payment given back.</summary>
    public const string TakenBack = "TakenBack";

    /// <summary>An owner moved money into their own wallet.</summary>
    public const string TakenOut = "TakenOut";

    public const string WalletFrozen = "WalletFrozen";
    public const string WalletClosed = "WalletClosed";
    public const string WalletOpen = "WalletOpen";
}
