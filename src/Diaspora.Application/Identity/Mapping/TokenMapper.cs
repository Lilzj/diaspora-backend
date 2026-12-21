using Diaspora.Application.Identity.Models;
using Diaspora.Contracts.Identity.V1.Responses;

namespace Diaspora.Application.Identity.Mapping;

/// <summary>
/// Projects a completed authentication onto the wire. This is the only place the
/// plaintext refresh token is copied out of the descriptor.
/// </summary>
public static class TokenMapper
{
    public const string BearerTokenType = "Bearer";

    public static TokenPairResponse ToResponse(
        AccessTokenDescriptor accessToken,
        RefreshTokenDescriptor refreshToken)
    {
        ArgumentNullException.ThrowIfNull(accessToken);
        ArgumentNullException.ThrowIfNull(refreshToken);

        return new TokenPairResponse
        {
            AccessToken = accessToken.Token,
            RefreshToken = refreshToken.Token,
            TokenType = BearerTokenType,
            ExpiresIn = accessToken.ExpiresInSeconds,
            AccessTokenExpiresAt = accessToken.ExpiresAt,
            RefreshTokenExpiresAt = refreshToken.ExpiresAt
        };
    }

    /// <param name="outcome">The session and tokens just issued.</param>
    /// <param name="user">Who they were issued to.</param>
    /// <param name="avatars">Where the member's photo is served from, when the host has Media.</param>
    /// <param name="cancelledDeletion">
    /// When the deletion this sign-in cancelled was due, if it cancelled one (21 Dec 2026).
    /// </param>
    public static AuthenticationResponse ToAuthenticationResponse(
        AuthenticationOutcome outcome,
        Domain.Identity.Users.User user,
        Abstractions.IAvatarUrlResolver? avatars = null,
        DateTimeOffset? cancelledDeletion = null)
    {
        ArgumentNullException.ThrowIfNull(outcome);

        return new AuthenticationResponse
        {
            Tokens = ToResponse(outcome.AccessToken, outcome.RefreshToken),
            User = UserMapper.ToProfileResponse(user, avatars),
            Access = AccessDecisionMapper.ToResponse(outcome.Access),
            SessionId = outcome.Session.Id.Value,
            DeletionCancelled = cancelledDeletion is { } wasScheduledFor
                ? new AccountDeletionCancelledResponse
                {
                    WasScheduledFor = wasScheduledFor,
                    Message = AccountDeletionWords.WelcomeBack
                }
                : null
        };
    }
}
