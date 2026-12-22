namespace Diaspora.Platform.Operations.Privacy;

/// <summary>
/// What has to be settled before an account can be deleted (owner's decision, 21 Dec 2026).
/// <para>
/// Money the member could still take out, and groups other people still belong to. Everything else
/// a member leaves behind is settled at erasure or forfeited, and is not a reason to refuse: reward
/// points and promotional credit are given up, and the preview says so.
/// </para>
/// </summary>
public enum AccountDeletionBlockerKind
{
    /// <summary>A wallet holds money the member could withdraw.</summary>
    WalletBalance = 0,

    /// <summary>A withdrawal was asked for and has not finished.</summary>
    PendingWithdrawal = 1,

    /// <summary>A refund the member asked for has not been paid or refused.</summary>
    PendingRefund = 2,

    /// <summary>A fundraiser the member organises still holds donations that were not used or given back.</summary>
    CampaignHoldingDonations = 3,

    /// <summary>The member owns a community that other members belong to.</summary>
    OwnsCommunityWithMembers = 4,

    /// <summary>The member owns an organization that other members belong to.</summary>
    OwnsOrganizationWithMembers = 5,

    /// <summary>The member is the only owner of an employer that has other members.</summary>
    OwnsEmployerWithMembers = 6,

    /// <summary>An organization the member owns runs a membership programme that has members.</summary>
    ProgrammeHasMembers = 7,

    /// <summary>
    /// A part of the platform could not be asked. Nothing is known about it, so the deletion waits:
    /// a check that failed is not a check that found nothing.
    /// </summary>
    CheckUnavailable = 8,

    /// <summary>The member is the only owner of a business in the directory that other people help run.</summary>
    OwnsProviderWithMembers = 9,

    /// <summary>Money the member has earned that has not reached their wallet yet.</summary>
    PendingEarnings = 10
}

/// <summary>
/// One thing that stops an account being deleted, in words the member reads.
/// <para>
/// <b>The kind serialises as its name</b>, as <see cref="ErasureResult"/>'s outcome does, and for the
/// same reason: the host registers no string-enum converter of its own, and a client should not need
/// a table to know what <c>"kind": 4</c> was.
/// </para>
/// </summary>
/// <param name="Module">The module that found it.</param>
/// <param name="Kind">What sort of thing it is.</param>
/// <param name="Description">What it is and what to do about it, in a sentence the member can act on.</param>
/// <param name="SubjectId">The wallet, withdrawal, fundraiser or group it is about, when there is one.</param>
/// <param name="SubjectName">That thing's name, when it has one.</param>
/// <param name="Amount">How much money, in the currency's major units, when it is about money.</param>
/// <param name="Currency">The ISO code of <paramref name="Amount"/>.</param>
public sealed record AccountDeletionBlocker(
    string Module,
    [property: System.Text.Json.Serialization.JsonConverter(
        typeof(System.Text.Json.Serialization.JsonStringEnumConverter))]
    AccountDeletionBlockerKind Kind,
    string Description,
    Guid? SubjectId = null,
    string? SubjectName = null,
    decimal? Amount = null,
    string? Currency = null);

/// <summary>
/// Finds what in one module stops a member's account being deleted.
/// <para>
/// <b>One per module, and each reads only its own repositories.</b> Only the module that holds a
/// wallet or a group knows whether it is settled. A provider must not create anything while it looks
/// either: asking whether a member holds money must not open an account for them.
/// </para>
/// <para>
/// A provider that throws is reported as <see cref="AccountDeletionBlockerKind.CheckUnavailable"/>
/// by the service that asks them all, so the deletion waits rather than going ahead unchecked.
/// </para>
/// </summary>
public interface IAccountDeletionBlockerProvider
{
    /// <summary>The owning module, as the module registry names it.</summary>
    string Module { get; }

    /// <summary>Everything in this module the member must settle first. Empty when there is nothing.</summary>
    Task<IReadOnlyList<AccountDeletionBlocker>> FindAsync(
        Guid userId, CancellationToken cancellationToken = default);
}
