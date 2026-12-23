using Diaspora.Application.Abstractions;
using Diaspora.Domain.Abstractions;
using Diaspora.Modules.Housing.Application.Mapping;
using Diaspora.Modules.Housing.Application.Services;
using Diaspora.Modules.Housing.Contracts.V1.Responses;
using Diaspora.Modules.Housing.Domain.Errors;
using Diaspora.Modules.Housing.Domain.Identifiers;
using Diaspora.Modules.Housing.Domain.Landlords;
using Diaspora.Modules.Housing.Domain.Listings;
using Diaspora.Modules.Housing.Domain.Reservations;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;
using Diaspora.SharedKernel.Results;

namespace Diaspora.Modules.Housing.Application.Reservations;

/// <summary>
/// Moves a reservation along.
/// <para>
/// <b>The units are settled in the save, by the reservation's own event</b> (22 Dec 2026), and not
/// here: every exit moves them between exactly two of held, occupied and free, and a member is one
/// of four who can end a reservation. A status change that committed without its settlement would
/// leave a home nobody can ever let, which is the failure this module works hardest to make
/// impossible. See <see cref="HousingUnitSettlement"/>.
/// </para>
/// <para>
/// <b>Who may do what differs by action.</b> Only the landlord may accept or decline — it is their
/// property. Either party may cancel, always, because a hold that could not be released traps a
/// home. Occupation may be recorded by either, because both know when somebody moved in.
/// </para>
/// </summary>
public sealed class UpdateHousingReservationCommandHandler
    : ICommandHandler<UpdateHousingReservationCommand, HousingReservationResponse>
{
    private readonly IHousingReservationRepository _reservations;
    private readonly IHousingListingRepository _listings;
    private readonly ILandlordProfileRepository _landlords;
    private readonly IUnitOfWork _unitOfWork;
    private readonly HousingAuthorizationService _authorization;
    private readonly IGuidGenerator _guids;
    private readonly IClock _clock;

    public UpdateHousingReservationCommandHandler(
        IHousingReservationRepository reservations,
        IHousingListingRepository listings,
        ILandlordProfileRepository landlords,
        IUnitOfWork unitOfWork,
        HousingAuthorizationService authorization,
        IGuidGenerator guids,
        IClock clock)
    {
        _reservations = reservations;
        _listings = listings;
        _landlords = landlords;
        _unitOfWork = unitOfWork;
        _authorization = authorization;
        _guids = guids;
        _clock = clock;
    }

    public async Task<Result<HousingReservationResponse>> Handle(
        UpdateHousingReservationCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var reservation = await _reservations.GetAsync(
            HousingReservationId.From(command.ReservationId), cancellationToken);

        if (reservation is null)
        {
            return Result.Failure<HousingReservationResponse>(
                HousingErrors.ReservationNotFound);
        }

        var party = await _authorization.RequirePartyAsync(
            reservation.SeekerUserId,
            reservation.LandlordId,
            HousingErrors.NotReservationParty,
            cancellationToken);

        if (party.IsFailure)
        {
            return Result.Failure<HousingReservationResponse>(party.Error);
        }

        var landlord = await _landlords.GetAsync(reservation.LandlordId, cancellationToken);
        var isLandlord = landlord?.OwnerUserId == party.Value;

        var applied = Apply(command, reservation, party.Value, isLandlord, _clock.UtcNow);

        if (applied.IsFailure)
        {
            return Result.Failure<HousingReservationResponse>(applied.Error);
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        var listing = await _listings.GetForReadAsync(reservation.ListingId, cancellationToken);

        return Result.Success(
            HousingRelocationMapper.ToResponse(reservation, listing, landlord));
    }

    private Result Apply(
        UpdateHousingReservationCommand command,
        HousingReservation reservation,
        UserId actorId,
        bool isLandlord,
        DateTimeOffset now)
    {
        var entryId = _guids.NewSequentialGuid();
        var request = command.Request;

        return request.Action?.Trim().ToLowerInvariant() switch
        {
            "accept" => isLandlord
                ? reservation.Accept(actorId, request.HoldExpiresAt, now, entryId)
                : Result.Failure(HousingErrors.NotReservationParty),

            "decline" => isLandlord
                ? reservation.Decline(actorId, request.Reason, now, entryId)
                : Result.Failure(HousingErrors.NotReservationParty),

            "leasesigned" or "lease-signed" =>
                reservation.RecordLeaseSigned(actorId, now, entryId),

            "occupy" => reservation.RecordOccupied(actorId, now, entryId),

            "cancel" => reservation.Cancel(actorId, request.Reason, now, entryId),

            "extend" => request.HoldExpiresAt is { } expiry
                ? reservation.ExtendHold(expiry, now)
                : Result.Failure(HousingErrors.ReservationWindowInvalid),

            _ => Result.Failure(HousingErrors.ReservationTransitionInvalid)
        };
    }
}
