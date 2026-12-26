using Diaspora.Application.Abstractions;
using Diaspora.Domain.Abstractions;
using Diaspora.Modules.Marketplace.Application.Services;
using Diaspora.Modules.Marketplace.Domain.Sellers;
using Diaspora.Modules.Marketplace.Infrastructure.Trust;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;
using Diaspora.SharedKernel.Results;

namespace Diaspora.Modules.Marketplace.Application.Sellers;

/// <summary>
/// Sends a seller verification claim to Trust and records that it went.
/// <para>
/// Trust is asked first and the profile is stamped second: a profile that names no case hears nothing
/// from Trust, so a claim recorded without one is a claim whose approval arrives with nowhere to land.
/// </para>
/// <para>
/// <b>Somebody who sells as themselves may have been checked already (24 Dec 2026).</b> They are verified at once, by
/// that check, when a reviewer has read the name on their page as well. When nobody has, that is all that is asked.
/// </para>
/// </summary>
public sealed class SubmitSellerVerificationCommandHandler
    : ICommandHandler<SubmitSellerVerificationCommand>
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly MarketplaceAuthorizationService _authorization;
    private readonly MarketplaceTrustVerificationProvider _trust;
    private readonly IClock _clock;

    public SubmitSellerVerificationCommandHandler(
        IUnitOfWork unitOfWork,
        MarketplaceAuthorizationService authorization,
        MarketplaceTrustVerificationProvider trust,
        IClock clock)
    {
        _unitOfWork = unitOfWork;
        _authorization = authorization;
        _trust = trust;
        _clock = clock;
    }

    public async Task<Result> Handle(
        SubmitSellerVerificationCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var seller = await _authorization.RequireSellerAsync(cancellationToken);

        if (seller.IsFailure)
        {
            return Result.Failure(seller.Error);
        }

        var caller = _authorization.CallerId!;

        var submitted = await _trust.SubmitSellerAsync(
            seller.Value, caller, command.Request, cancellationToken);

        if (submitted.IsFailure)
        {
            return Result.Failure(submitted.Error);
        }

        var recorded = Record(seller.Value, caller, submitted.Value);

        if (recorded.IsFailure)
        {
            return recorded;
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return Result.Success();
    }

    private Result Record(SellerProfile seller, UserId caller, MarketplaceVerificationCase asked)
    {
        if (asked.Standing is { } standing)
        {
            seller.ApplyStandingVerification(
                standing.VerificationId, standing.VerificationType, standing.ApprovedAt, _clock.UtcNow);

            return Result.Success();
        }

        // An answer to a reviewer (23 Dec 2026) is on a case that this page asked for already: nothing to record. A page
        // with a badge does not name that case (24 Dec 2026).
        return asked.IsAnswer
            && (seller.TrustMark.IsVerified || seller.TrustMark.VerificationId == asked.VerificationId)
                ? Result.Success()
                : seller.SubmitForVerification(
                    _clock.UtcNow, caller, asked.VerificationId, asked.IsDuplicate);
    }
}
