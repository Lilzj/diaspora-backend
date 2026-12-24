using Diaspora.Contracts.Trust.V1.Verification;
using Diaspora.Modules.Housing.Domain.Enums;
using Diaspora.Modules.Housing.Domain.Landlords;
using Diaspora.Modules.Housing.Domain.ValueObjects;
using Diaspora.Modules.Housing.Infrastructure.Trust;
using Diaspora.Platform.Services.Abstractions;

namespace Diaspora.Modules.Housing.Application.Services;

/// <summary>
/// The name on a landlord's page, and the person who has to have read it before there is a badge beside it (24 Dec 2026).
/// <para>
/// <b>The owner decided so.</b> Whoever lets is checked first, and a page waits for one thing at a time. From then on it
/// shows what became of its name, and nobody sends their papers again for that.
/// </para>
/// </summary>
public sealed class LandlordNames
{
    private readonly HousingTrustVerificationProvider _trust;
    private readonly IClock _clock;

    public LandlordNames(HousingTrustVerificationProvider trust, IClock clock)
    {
        _trust = trust;
        _clock = clock;
    }

    /// <summary>
    /// Shows what became of a name that nobody has accepted, and asks about one that nobody was asked to read.
    /// </summary>
    /// <param name="landlord">Somebody who has been checked.</param>
    /// <param name="name">What Trust says of the name on their page.</param>
    /// <param name="cancellationToken">Stops it.</param>
    public async Task ShowAsync(
        LandlordProfile landlord, PageNameCheck? name, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(landlord);

        name ??= await SendAsync(landlord, cancellationToken);

        landlord.ApplyNameCheck(StateOf(name.State), name.VerificationId, name.Reason, name.At, _clock.UtcNow);
    }

    /// <summary>
    /// What another name would mean for this page, or null when it shows the same one. Asked before the change, because
    /// the page does not say afterwards how it stood with the last name.
    /// </summary>
    public async Task<PageRename?> FindRenameAsync(
        LandlordProfile landlord, LandlordIdentity next, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(landlord);
        ArgumentNullException.ThrowIfNull(next);

        if (next.ShownName == landlord.Identity.ShownName)
        {
            return null;
        }

        var last = await _trust.FindNameAsync(landlord, landlord.Identity, cancellationToken);
        var name = await _trust.FindNameAsync(landlord, next, cancellationToken);

        return new PageRename(
            IsRead: name is { State: PageNameState.Read },
            IsAllThatIsMissing: landlord.IsVerified || landlord.TrustMark.Names(last?.VerificationId));
    }

    /// <summary>
    /// Follows a new name: nobody has to read the last one any more, and the new one goes to the reviewers unless they
    /// know it. A landlord who has not been checked has that to wait for first.
    /// </summary>
    public async Task FollowAsync(
        LandlordProfile landlord, PageRename rename, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(landlord);
        ArgumentNullException.ThrowIfNull(rename);

        await _trust.TakeBackOtherNamesAsync(landlord, cancellationToken);

        if (!rename.IsAllThatIsMissing
            || await _trust.FindStandingAsync(landlord, cancellationToken) is not { } standing)
        {
            return;
        }

        if (rename.IsRead)
        {
            landlord.ApplyStandingVerification(
                standing.VerificationId, standing.VerificationType, standing.ApprovedAt, _clock.UtcNow);
        }
        else
        {
            await ShowAsync(
                landlord,
                await _trust.FindNameAsync(landlord, landlord.Identity, cancellationToken),
                cancellationToken);
        }
    }

    /// <summary>
    /// Has the name read. When Trust does not take the question, nothing of this is kept: its news is delivered again, and
    /// a landlord who wanted another name tries once more.
    /// </summary>
    private async Task<PageNameCheck> SendAsync(LandlordProfile landlord, CancellationToken cancellationToken)
    {
        var sent = await _trust.SubmitNameAsync(landlord, cancellationToken);

        if (sent.IsFailure)
        {
            throw new InvalidOperationException(
                $"Trust did not take the name of landlord {landlord.Id.Value}: {sent.Error.Description}");
        }

        return new PageNameCheck
        {
            VerificationId = sent.Value.VerificationId,
            State = PageNameState.Waiting,
            At = _clock.UtcNow
        };
    }

    /// <summary>Never verified: a name says nothing about who is behind it.</summary>
    private static HousingVerificationState StateOf(PageNameState name) => name switch
    {
        PageNameState.Waiting => HousingVerificationState.Pending,
        PageNameState.Refused => HousingVerificationState.Rejected,
        PageNameState.Withdrawn => HousingVerificationState.Revoked,
        _ => HousingVerificationState.Unverified
    };
}

/// <summary>A page that is about to show another name (24 Dec 2026).</summary>
/// <param name="IsRead">Whether a person has read the new name for this page before.</param>
/// <param name="IsAllThatIsMissing">
/// Whether whoever is behind the page has been checked, as far as the page knows: it has its badge, or waits for nothing
/// but its name.
/// </param>
public sealed record PageRename(bool IsRead, bool IsAllThatIsMissing);
