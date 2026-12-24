using Diaspora.Contracts.Trust.V1.Verification;
using Diaspora.Modules.Marketplace.Domain.Enums;
using Diaspora.Modules.Marketplace.Domain.Sellers;
using Diaspora.Modules.Marketplace.Domain.ValueObjects;
using Diaspora.Modules.Marketplace.Infrastructure.Trust;
using Diaspora.Platform.Services.Abstractions;

namespace Diaspora.Modules.Marketplace.Application.Services;

/// <summary>
/// The name on a seller's page, and the person who has to have read it before there is a badge beside it (24 Dec 2026).
/// <para>
/// <b>The owner decided so.</b> Whoever sells is checked first, and a page waits for one thing at a time. From then on it
/// shows what became of its name, and nobody sends their papers again for that.
/// </para>
/// </summary>
public sealed class SellerNames
{
    private readonly MarketplaceTrustVerificationProvider _trust;
    private readonly IClock _clock;

    public SellerNames(MarketplaceTrustVerificationProvider trust, IClock clock)
    {
        _trust = trust;
        _clock = clock;
    }

    /// <summary>
    /// Shows what became of a name that nobody has accepted, and asks about one that nobody was asked to read.
    /// </summary>
    /// <param name="seller">Somebody who has been checked.</param>
    /// <param name="name">What Trust says of the name on their page.</param>
    /// <param name="cancellationToken">Stops it.</param>
    public async Task ShowAsync(
        SellerProfile seller, PageNameCheck? name, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(seller);

        name ??= await SendAsync(seller, cancellationToken);

        seller.ApplyNameCheck(StateOf(name.State), name.VerificationId, name.Reason, name.At, _clock.UtcNow);
    }

    /// <summary>
    /// What another name or type would mean for this page, or null when it keeps both. Asked before the change, because
    /// the page does not say afterwards how it stood with the last name.
    /// <para>
    /// A seller who changes type lets go of the check on what they were, so a name is never all that is missing then.
    /// </para>
    /// </summary>
    public async Task<PageRename?> FindRenameAsync(
        SellerProfile seller, SellerIdentity next, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(seller);
        ArgumentNullException.ThrowIfNull(next);

        if (next.Kind != seller.Identity.Kind)
        {
            return new PageRename(IsRead: false, IsAllThatIsMissing: false);
        }

        if (next.ShownName == seller.Identity.ShownName)
        {
            return null;
        }

        var last = await _trust.FindNameAsync(seller, seller.Identity, cancellationToken);
        var name = await _trust.FindNameAsync(seller, next, cancellationToken);

        return new PageRename(
            IsRead: name is { State: PageNameState.Read },
            IsAllThatIsMissing: seller.IsVerified || seller.TrustMark.Names(last?.VerificationId));
    }

    /// <summary>
    /// Follows a new name: nobody has to read the last one any more, and the new one goes to the reviewers unless they
    /// know it. A seller who has not been checked has that to wait for first.
    /// </summary>
    public async Task FollowAsync(
        SellerProfile seller, PageRename rename, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(seller);
        ArgumentNullException.ThrowIfNull(rename);

        await _trust.TakeBackOtherNamesAsync(seller, cancellationToken);

        if (!rename.IsAllThatIsMissing
            || await _trust.FindStandingAsync(seller, cancellationToken) is not { } standing)
        {
            return;
        }

        if (rename.IsRead)
        {
            seller.ApplyStandingVerification(
                standing.VerificationId, standing.VerificationType, standing.ApprovedAt, _clock.UtcNow);
        }
        else
        {
            await ShowAsync(
                seller,
                await _trust.FindNameAsync(seller, seller.Identity, cancellationToken),
                cancellationToken);
        }
    }

    /// <summary>
    /// Has the name read. When Trust does not take the question, nothing of this is kept: its news is delivered again, and
    /// a seller who wanted another name tries once more.
    /// </summary>
    private async Task<PageNameCheck> SendAsync(SellerProfile seller, CancellationToken cancellationToken)
    {
        var sent = await _trust.SubmitNameAsync(seller, cancellationToken);

        if (sent.IsFailure)
        {
            throw new InvalidOperationException(
                $"Trust did not take the name of seller {seller.Id.Value}: {sent.Error.Description}");
        }

        return new PageNameCheck
        {
            VerificationId = sent.Value.VerificationId,
            State = PageNameState.Waiting,
            At = _clock.UtcNow
        };
    }

    /// <summary>Never verified: a name says nothing about who is behind it.</summary>
    private static ListingVerificationState StateOf(PageNameState name) => name switch
    {
        PageNameState.Waiting => ListingVerificationState.Pending,
        PageNameState.Refused => ListingVerificationState.Rejected,
        PageNameState.Withdrawn => ListingVerificationState.Revoked,
        _ => ListingVerificationState.None
    };
}

/// <summary>A page that is about to show another name, or another type of seller (24 Dec 2026).</summary>
/// <param name="IsRead">Whether a person has read the new name for this page before.</param>
/// <param name="IsAllThatIsMissing">
/// Whether whoever is behind the page has been checked, as far as the page knows: it has its badge, or waits for nothing
/// but its name.
/// </param>
public sealed record PageRename(bool IsRead, bool IsAllThatIsMissing);
