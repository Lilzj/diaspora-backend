using System.Text.Json.Serialization;
using Diaspora.Contracts.Events;
using Diaspora.Contracts.Trust.V1.Verification;

namespace Diaspora.Contracts.Trust.V1.Events;

/// <summary>
/// The Trust &amp; Verification Engine's published events.
/// <para>
/// They live in <c>Diaspora.Contracts</c> rather than inside the Trust module for the same
/// reason Identity's do: a consumer must be able to parse the event without referencing the
/// module that raised it. A Jobs module reacting to <see cref="TrustLevelChangedIntegrationEvent"/>
/// takes a dependency on this assembly and on nothing of Trust's.
/// </para>
/// <para>
/// <b>Versioning.</b> The <c>V1</c> namespace segment is the version. These records are
/// additive-only: a new optional property is a compatible change, anything else is a
/// <c>V2</c> type published alongside V1 until consumers migrate. Renaming a property here
/// silently breaks every deserialiser in the estate, which is exactly the failure a published
/// contract exists to prevent.
/// </para>
/// <para>
/// <b>Outbox readiness.</b> Every event carries its own <c>EventId</c> and <c>OccurredAt</c>
/// from <see cref="IntegrationEvent"/>, and every payload is a flat, serialisable record with
/// no domain types — so the same instance that is dispatched in-process today can be written
/// to an outbox table and relayed later without changing shape. Consumers must treat
/// <c>EventId</c> as the idempotency key: at-least-once delivery is the assumption.
/// </para>
/// <para>
/// <b>Published again when the person answers a reviewer who asked for more (23 Dec 2026)</b>, with the same
/// <see cref="VerificationId"/>. The latest one says what the check is about: an answer may name another country.
/// </para>
/// </summary>
public sealed record VerificationSubmittedIntegrationEvent : IntegrationEvent
{
    public required Guid VerificationId { get; init; }

    public required Guid UserId { get; init; }

    /// <summary>The <c>VerificationType</c> name.</summary>
    public required string VerificationType { get; init; }

    public string? Nationality { get; init; }

    public string? ResidenceCountry { get; init; }

    public string? TargetCountry { get; init; }

    public required DateTimeOffset SubmittedAt { get; init; }

    /// <summary>
    /// The approved country check that still proves <see cref="TargetCountry"/> while this one is open. See
    /// <see cref="VerificationRevokedIntegrationEvent.ResidencyRestsOn"/>. Added on 24 Dec 2026, additive and optional.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StandingVerification? ResidencyRestsOn { get; init; }
}

/// <summary>
/// A verification was approved, in whole or in part.
/// <para>
/// The event that ultimately reaches Identity as a <c>Granted</c> trust decision. Note it
/// does not itself change anyone's access state — per ADR-002 that happens only through
/// <c>POST /api/v1/trust/decisions</c>, and this event is the trigger for making that call,
/// not a substitute for it.
/// </para>
/// <para>
/// <b>Read <see cref="Partial"/> before granting anything.</b> Part of an approval gives the member nothing until
/// the rest is approved (the owner, 23 Dec 2026).
/// </para>
/// </summary>
public sealed record VerificationApprovedIntegrationEvent : IntegrationEvent
{
    public required Guid VerificationId { get; init; }

    public required Guid UserId { get; init; }

    public required string VerificationType { get; init; }

    public string? TargetCountry { get; init; }

    /// <summary>
    /// True when only part of the claim was approved. It answers somebody who was waiting, and marks nothing as
    /// verified. The rest may be approved later under the same <see cref="VerificationId"/>.
    /// </summary>
    public required bool Partial { get; init; }

    /// <summary>
    /// What is still missing, in the reviewer's words to the member. Only on a partial approval. Added on
    /// 23 Dec 2026, additive and optional, and left out when there is nothing to say.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Details { get; init; }

    /// <summary>When the grant lapses. Null means it does not.</summary>
    public DateTimeOffset? ExpiresAt { get; init; }

    public required DateTimeOffset ApprovedAt { get; init; }

    /// <summary>
    /// Whether this verifies the member as a person: the counterpart of
    /// <see cref="VerificationRevokedIntegrationEvent.EndedMemberVerification"/>.
    /// <para>
    /// False for a check on a business, a home or an organisation, false for a confirmed phone number or email
    /// address, and false when only part of it was approved. Which kinds verify a person is Trust's to decide, so
    /// it says so here and no consumer keeps a list.
    /// </para>
    /// <para>
    /// Added on 23 Dec 2026, additive and optional. Null on any payload serialised before then.
    /// </para>
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? VerifiesMember { get; init; }

    /// <summary>
    /// The page this check was on, such as a guide, a home or an organisation: the subject it was asked for with. Null
    /// for a check on the member.
    /// <para>
    /// A page can be checked more than once and keeps one case, so this finds it when the case does not. What stands on
    /// it now is <c>IMemberVerificationReader</c>'s to say, and no event's: another check may have been decided since.
    /// </para>
    /// <para>
    /// Added on 24 Dec 2026, additive and optional.
    /// </para>
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? SubjectId { get; init; }

    /// <summary>
    /// Another approved country check that proves <see cref="TargetCountry"/> for longer than this one does. See
    /// <see cref="VerificationRevokedIntegrationEvent.ResidencyRestsOn"/>. Added on 24 Dec 2026, additive and optional.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StandingVerification? ResidencyRestsOn { get; init; }
}

public sealed record VerificationRejectedIntegrationEvent : IntegrationEvent
{
    public required Guid VerificationId { get; init; }

    public required Guid UserId { get; init; }

    public required string VerificationType { get; init; }

    /// <summary>
    /// The country community the refused claim was about, for a <c>Country</c> verification.
    /// Null for every other type, and null on any payload serialised before B3.0.1.
    /// <para>
    /// Added in <b>B3.0.1</b>, additive and optional. Without it a consumer holding a
    /// per-country residency projection could not attribute a refusal to a country, and the
    /// only alternative — inferring from the member's most recent submission — is wrong the
    /// first time someone has two in flight, and wrong invisibly. See the
    /// <c>docs/trust/contract-evolution-b3.0.1.md</c> report.
    /// </para>
    /// </summary>
    public string? TargetCountry { get; init; }

    /// <summary>SCREAMING_SNAKE reason code.</summary>
    public required string ReasonCode { get; init; }

    public string? Details { get; init; }

    public required DateTimeOffset RejectedAt { get; init; }

    /// <summary>
    /// The page this check was on, such as a guide, a home or an organisation. Null for a check on the member.
    /// See <see cref="VerificationApprovedIntegrationEvent.SubjectId"/>. Added on 24 Dec 2026, additive and optional.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? SubjectId { get; init; }

    /// <summary>
    /// The approved country check that proves <see cref="TargetCountry"/> although this one was refused. See
    /// <see cref="VerificationRevokedIntegrationEvent.ResidencyRestsOn"/>. Added on 24 Dec 2026, additive and optional.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StandingVerification? ResidencyRestsOn { get; init; }
}

/// <summary>A granted verification lapsed because its evidence expired.</summary>
public sealed record VerificationExpiredIntegrationEvent : IntegrationEvent
{
    public required Guid VerificationId { get; init; }

    public required Guid UserId { get; init; }

    public required string VerificationType { get; init; }

    /// <summary>
    /// The country community the lapsed grant was about. Null for every other type, and null
    /// on any payload serialised before B3.0.1.
    /// <para>
    /// Added in <b>B3.0.1</b> for consistency with the rest of the verification lifecycle. A
    /// consumer could already attribute a lapse by matching
    /// <see cref="VerificationId"/> against the approval it recorded earlier, but that only
    /// works if it saw the approval — which a consumer that joined the platform later, or
    /// rebuilt its projection from a partial replay, did not.
    /// </para>
    /// </summary>
    public string? TargetCountry { get; init; }

    public required DateTimeOffset ExpiredAt { get; init; }

    /// <summary>
    /// The page this check was on, such as a guide, a home or an organisation. Null for a check on the member.
    /// See <see cref="VerificationApprovedIntegrationEvent.SubjectId"/>. Added on 24 Dec 2026, additive and optional.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? SubjectId { get; init; }

    /// <summary>
    /// The approved country check that proves <see cref="TargetCountry"/> although this one ran out. See
    /// <see cref="VerificationRevokedIntegrationEvent.ResidencyRestsOn"/>. Added on 24 Dec 2026, additive and optional.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StandingVerification? ResidencyRestsOn { get; init; }
}

/// <summary>An approved verification was withdrawn for cause.</summary>
public sealed record VerificationRevokedIntegrationEvent : IntegrationEvent
{
    public required Guid VerificationId { get; init; }

    public required Guid UserId { get; init; }

    public required string VerificationType { get; init; }

    /// <summary>
    /// The country community the withdrawn grant was about. Null for every other type, and
    /// null on any payload serialised before B3.0.1.
    /// <para>
    /// Added in <b>B3.0.1</b>, for the same reason as on
    /// <see cref="VerificationExpiredIntegrationEvent"/>: identifier-matching works only for a
    /// consumer that saw the approval.
    /// </para>
    /// </summary>
    public string? TargetCountry { get; init; }

    public required string Reason { get; init; }

    public required DateTimeOffset RevokedAt { get; init; }

    /// <summary>
    /// True when only part of the claim had been approved, which gave the member nothing, so this takes nothing.
    /// Added on 23 Dec 2026, additive and optional.
    /// </summary>
    public bool Partial { get; init; }

    /// <summary>
    /// Whether this ended the member's own verification: the check verified them as a person, and no other check
    /// of theirs that does is still granted.
    /// <para>
    /// False for a check on a business, a home or an organisation, false while another check verifies the
    /// member, and false when only part of it was approved. None of them can be read off
    /// <see cref="VerificationType"/> alone, so Trust says it.
    /// </para>
    /// <para>
    /// Added on 22 Dec 2026, additive and optional. Null on any payload serialised before then, when every
    /// withdrawal was treated as ending it.
    /// </para>
    /// </summary>
    public bool? EndedMemberVerification { get; init; }

    /// <summary>
    /// The member's other approved country check on <see cref="TargetCountry"/>. Their residency there did not end with
    /// this one, and rests on that one instead. Left out when no other stands, and for every other kind of check.
    /// <para>
    /// This is how things were at <see cref="RevokedAt"/>. The events of two checks arrive in no fixed order, so do not
    /// apply it over something decided later. Every event about a country check says it, so the latest of them has it
    /// right, whichever check that one was about. Only the withdrawal of a part does not: it proved nothing, so there is
    /// nothing to end or to move, and that event is to be passed over.
    /// </para>
    /// <para>
    /// Added on 24 Dec 2026, additive and optional.
    /// </para>
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StandingVerification? ResidencyRestsOn { get; init; }

    /// <summary>
    /// The page this check was on, such as a guide, a home or an organisation. Null for a check on the member.
    /// See <see cref="VerificationApprovedIntegrationEvent.SubjectId"/>. Added on 24 Dec 2026, additive and optional.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? SubjectId { get; init; }
}

public sealed record AppealSubmittedIntegrationEvent : IntegrationEvent
{
    public required Guid AppealId { get; init; }

    public required Guid UserId { get; init; }

    /// <summary>Verification, Content, Suspension, Publishing.</summary>
    public required string AppealType { get; init; }

    public required string TargetId { get; init; }

    public required DateTimeOffset SubmittedAt { get; init; }
}

public sealed record AppealApprovedIntegrationEvent : IntegrationEvent
{
    public required Guid AppealId { get; init; }

    public required Guid UserId { get; init; }

    public required string AppealType { get; init; }

    public required string TargetId { get; init; }

    public string? Explanation { get; init; }

    public required DateTimeOffset DecidedAt { get; init; }

    /// <summary>
    /// The reviewer who approved it. Additive: null on approvals published before it was carried.
    /// A consumer acting on the approval, such as lifting a points hold, acts in this name.
    /// </summary>
    public Guid? DecidedByUserId { get; init; }
}

public sealed record AppealRejectedIntegrationEvent : IntegrationEvent
{
    public required Guid AppealId { get; init; }

    public required Guid UserId { get; init; }

    public required string AppealType { get; init; }

    public required string TargetId { get; init; }

    public string? Explanation { get; init; }

    public required DateTimeOffset DecidedAt { get; init; }
}

/// <summary>
/// A member's trust tier moved, in either direction.
/// <para>
/// The single most widely consumed Trust event: any module gating a capability on trust
/// should invalidate its cached answer when this arrives.
/// </para>
/// </summary>
public sealed record TrustLevelChangedIntegrationEvent : IntegrationEvent
{
    public required Guid UserId { get; init; }

    /// <summary>The module's own tier name — Untrusted, Basic, Provisional, Verified, Trusted, Steward.</summary>
    public required string PreviousLevel { get; init; }

    public required string CurrentLevel { get; init; }

    /// <summary>
    /// The coarse <c>Platform.TrustLevel</c> the tier projects onto — None, Basic, Verified,
    /// Premium. Carried alongside so a consumer that only cares about the four-value ladder
    /// need not know the module's finer one.
    /// </summary>
    public required string PlatformTrustLevel { get; init; }

    public required string Reason { get; init; }

    public required DateTimeOffset ChangedAt { get; init; }
}

public sealed record BadgeAwardedIntegrationEvent : IntegrationEvent
{
    public required Guid UserId { get; init; }

    public required string Badge { get; init; }

    public string? CountryCode { get; init; }

    public required DateTimeOffset AwardedAt { get; init; }
}

public sealed record BadgeRevokedIntegrationEvent : IntegrationEvent
{
    public required Guid UserId { get; init; }

    public required string Badge { get; init; }

    public string? CountryCode { get; init; }

    public required string Reason { get; init; }

    public required DateTimeOffset RevokedAt { get; init; }
}

/// <summary>A member became eligible to publish guides.</summary>
public sealed record ContributorApprovedIntegrationEvent : IntegrationEvent
{
    public required Guid UserId { get; init; }

    public string? CountryCode { get; init; }

    public required DateTimeOffset ApprovedAt { get; init; }
}

/// <summary>A member joined the community guide programme.</summary>
public sealed record GuideApprovedIntegrationEvent : IntegrationEvent
{
    public required Guid UserId { get; init; }

    public string? CountryCode { get; init; }

    public required DateTimeOffset ApprovedAt { get; init; }
}

/// <summary>An organisation's verification was granted.</summary>
public sealed record OrganizationVerifiedIntegrationEvent : IntegrationEvent
{
    public required Guid UserId { get; init; }

    public required Guid VerificationId { get; init; }

    /// <summary>
    /// The country the organisation was verified in, when the claim named one.
    /// <para>
    /// Added in <b>B3.0.1</b>. This event, <see cref="ContributorApprovedIntegrationEvent"/>
    /// and <see cref="GuideApprovedIntegrationEvent"/> are siblings raised from one approval,
    /// and the other two already carried <c>CountryCode</c>. A consumer switching on the three
    /// had to special-case this one for no reason a reader could reconstruct.
    /// </para>
    /// </summary>
    public string? CountryCode { get; init; }

    public required DateTimeOffset VerifiedAt { get; init; }
}

/// <summary>
/// A member's reputation level changed.
/// <para>
/// Separate from <see cref="TrustLevelChangedIntegrationEvent"/> because the two ladders move
/// independently: reputation is earned by contributing, trust by proving. A search-ranking
/// consumer wants this one; an authorisation consumer wants the other.
/// </para>
/// </summary>
public sealed record ReputationLevelChangedIntegrationEvent : IntegrationEvent
{
    public required Guid UserId { get; init; }

    public required string PreviousLevel { get; init; }

    public required string CurrentLevel { get; init; }

    public required int CombinedScore { get; init; }

    public required DateTimeOffset ChangedAt { get; init; }
}

/// <summary>
/// A member's risk level changed, in either direction (RWD-14, CS-4b).
/// <para>
/// The level only: Low, Medium, High. The score and the factors behind it are staff-only and stay in
/// Trust, because a member, or a module, that can read the score can tune against it. The Financial
/// Platform holds a member's points when the level becomes High; nothing acts on a fall.
/// </para>
/// </summary>
public sealed record MemberRiskLevelChangedIntegrationEvent : IntegrationEvent
{
    public required Guid UserId { get; init; }

    public required string PreviousLevel { get; init; }

    public required string CurrentLevel { get; init; }

    public required DateTimeOffset ChangedAt { get; init; }
}

/// <summary>
/// A reviewer asked a member for more before deciding their verification (7 Nov 2026). The domain
/// event was raised and nothing handled it, so the member was never told what was missing.
/// </summary>
public sealed record VerificationMoreInformationRequestedIntegrationEvent : IntegrationEvent
{
    public required Guid VerificationId { get; init; }

    public required Guid UserId { get; init; }

    public required string VerificationType { get; init; }

    /// <summary>What the reviewer asked for, in their words.</summary>
    public required string Details { get; init; }

    public required DateTimeOffset RequestedAt { get; init; }
}
