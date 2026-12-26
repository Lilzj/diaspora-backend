using Diaspora.Application.Abstractions;
using Diaspora.Domain.Abstractions;
using Diaspora.Modules.Housing.Application.Services;
using Diaspora.Modules.Housing.Infrastructure.Trust;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Results;

namespace Diaspora.Modules.Housing.Application.Listings;

/// <summary>
/// Lodges a verification claim for one property with Trust.
/// <para>
/// Trust is asked before the aggregate is marked pending, and the order matters: marking first
/// would leave a property in Pending with no case behind it whenever Trust was unavailable, and only
/// Trust's answer says whether the last case is still open.
/// </para>
/// </summary>
public sealed class SubmitListingVerificationCommandHandler
    : ICommandHandler<SubmitListingVerificationCommand, Guid>
{
    private readonly HousingListingWriteGate _gate;
    private readonly IUnitOfWork _unitOfWork;
    private readonly HousingAuthorizationService _authorization;
    private readonly HousingTrustVerificationProvider _trust;
    private readonly IClock _clock;

    public SubmitListingVerificationCommandHandler(
        HousingListingWriteGate gate,
        IUnitOfWork unitOfWork,
        HousingAuthorizationService authorization,
        HousingTrustVerificationProvider trust,
        IClock clock)
    {
        _gate = gate;
        _unitOfWork = unitOfWork;
        _authorization = authorization;
        _trust = trust;
        _clock = clock;
    }

    public async Task<Result<Guid>> Handle(
        SubmitListingVerificationCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var listing = await _gate.LoadAsync(command.ListingId, cancellationToken);

        if (listing.IsFailure)
        {
            return Result.Failure<Guid>(listing.Error);
        }

        // The caller, whom the gate has let through because the property is theirs. A reviewer compares their name with
        // the one on the papers.
        var landlord = await _authorization.RequireLandlordAsync(cancellationToken);

        if (landlord.IsFailure)
        {
            return Result.Failure<Guid>(landlord.Error);
        }

        var submitted = await _trust.SubmitListingAsync(
            listing.Value, landlord.Value, command.Request, cancellationToken);

        if (submitted.IsFailure)
        {
            return Result.Failure<Guid>(submitted.Error);
        }

        var verificationId = submitted.Value.VerificationId;
        var mark = listing.Value.TrustMark;

        // An answer to a reviewer (23 Dec 2026) is on a case that this page asked for already: nothing to record. A page
        // with a badge does not name that case (24 Dec 2026).
        var marked = submitted.Value.IsAnswer && (mark.IsVerified || mark.VerificationId == verificationId)
            ? Result.Success()
            : listing.Value.SubmitForVerification(
                verificationId, landlord.Value.OwnerUserId, _clock.UtcNow, submitted.Value.IsDuplicate);

        if (marked.IsFailure)
        {
            return Result.Failure<Guid>(marked.Error);
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return Result.Success(verificationId);
    }
}
