using Diaspora.Application.Abstractions;
using Diaspora.Domain.Abstractions;
using Diaspora.Modules.Housing.Application.Services;
using Diaspora.Modules.Housing.Domain.Landlords;
using Diaspora.Modules.Housing.Infrastructure.Trust;
using Diaspora.SharedKernel.Identity;
using Diaspora.SharedKernel.Results;

namespace Diaspora.Modules.Housing.Application.Landlords;

/// <summary>
/// Lodges a verification claim for the caller's landlord profile with Trust.
/// <para>
/// <b>Trust is asked before the aggregate is marked pending, and the order matters.</b> Marking
/// first would leave a profile in Pending with no case behind it whenever Trust was unavailable, and
/// only Trust's answer says whether the last case is still open.
/// </para>
/// <para>
/// <b>Somebody who lets as themselves may have been checked already (24 Dec 2026).</b> They are verified at once, by
/// that check, when a reviewer has read the name on their page as well. When nobody has, that is all that is asked.
/// </para>
/// </summary>
public sealed class SubmitLandlordVerificationCommandHandler
    : ICommandHandler<SubmitLandlordVerificationCommand, Guid>
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly HousingAuthorizationService _authorization;
    private readonly HousingTrustVerificationProvider _trust;
    private readonly Platform.Services.Abstractions.IClock _clock;

    public SubmitLandlordVerificationCommandHandler(
        IUnitOfWork unitOfWork,
        HousingAuthorizationService authorization,
        HousingTrustVerificationProvider trust,
        Platform.Services.Abstractions.IClock clock)
    {
        _unitOfWork = unitOfWork;
        _authorization = authorization;
        _trust = trust;
        _clock = clock;
    }

    public async Task<Result<Guid>> Handle(
        SubmitLandlordVerificationCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var landlord = await _authorization.RequireLandlordAsync(cancellationToken);

        if (landlord.IsFailure)
        {
            return Result.Failure<Guid>(landlord.Error);
        }

        var caller = _authorization.RequireCaller();

        if (caller.IsFailure)
        {
            return Result.Failure<Guid>(caller.Error);
        }

        // Ask Trust first. See the class summary for why the order is not arbitrary.
        var submitted = await _trust.SubmitLandlordAsync(
            landlord.Value, caller.Value, command.Request, cancellationToken);

        if (submitted.IsFailure)
        {
            return Result.Failure<Guid>(submitted.Error);
        }

        var marked = Record(landlord.Value, caller.Value, submitted.Value);

        if (marked.IsFailure)
        {
            return Result.Failure<Guid>(marked.Error);
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return Result.Success(submitted.Value.VerificationId);
    }

    private Result Record(LandlordProfile landlord, UserId caller, HousingVerificationCase asked)
    {
        if (asked.Standing is { } standing)
        {
            landlord.ApplyStandingVerification(
                standing.VerificationId, standing.VerificationType, standing.ApprovedAt, _clock.UtcNow);

            return Result.Success();
        }

        // An answer to a reviewer (23 Dec 2026) is on a case that this page asked for already: nothing to record. A page
        // with a badge does not name that case (24 Dec 2026).
        return asked.IsAnswer
            && (landlord.IsVerified || landlord.TrustMark.VerificationId == asked.VerificationId)
                ? Result.Success()
                : landlord.SubmitForVerification(
                    asked.VerificationId, caller, _clock.UtcNow, asked.IsDuplicate);
    }
}
