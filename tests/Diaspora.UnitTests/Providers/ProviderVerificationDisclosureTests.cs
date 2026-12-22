using Diaspora.Modules.Providers.Application.Mapping;
using Diaspora.Modules.Providers.Domain.Enums;
using Diaspora.Modules.Providers.Domain.Identifiers;
using Diaspora.Modules.Providers.Domain.Providers;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Xunit;

namespace Diaspora.UnitTests.Providers;

/// <summary>
/// How a check on a business went is told to the people who run it — 22 Dec 2026. Asked of every state there
/// is, each with nothing else on the business: beside a current grant the summary reads Verified whatever else
/// happened, which would hide a state that leaks.
/// </summary>
public sealed class ProviderVerificationDisclosureTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);

    private static readonly DateOnly Today = new(2026, 12, 22);

    private static readonly UserId Owner = UserId.From(Guid.Parse("00000000-0000-0000-0000-0000000000a1"));

    public static TheoryData<ProviderVerificationState> States => [.. Enum.GetValues<ProviderVerificationState>()];

    [Theory]
    [MemberData(nameof(States))]
    public void Any_other_reader_is_told_only_whether_it_is_proven(ProviderVerificationState state)
    {
        var provider = CheckedAs(state);
        var proven = state == ProviderVerificationState.Verified;

        var badge = ProviderMapper.ToVerification(provider, Now, canManage: false, forStaff: false);
        var licence = ProviderMapper.ToCertification(provider.Certifications.Single(), Today, canManage: false);

        badge.IsVerified.Should().Be(proven);
        badge.Status.Should().Be(proven ? "Verified" : "Unverified");
        badge.VerifiedKinds.Should().HaveCount(proven ? 1 : 0);
        badge.Claims.Should().BeEmpty();

        licence.IsVerified.Should().Be(proven);
        licence.Status.Should().Be(proven ? "Verified" : "Claimed");
        licence.EvidenceMediaId.Should().BeNull();
    }

    [Theory]
    [MemberData(nameof(States))]
    public void The_people_who_run_it_are_told_how_it_went(ProviderVerificationState state)
    {
        var provider = CheckedAs(state);

        string[] raised = state == ProviderVerificationState.Unverified ? [] : [state.ToString()];

        var checks = ProviderMapper.ToVerification(provider, Now, canManage: true, forStaff: false);
        var licence = ProviderMapper.ToCertification(provider.Certifications.Single(), Today, canManage: true);

        checks.Status.Should().Be(state.ToString());
        checks.Claims.Select(claim => claim.State).Should().Equal(raised);

        licence.Status.Should().Be(state switch
        {
            ProviderVerificationState.Unverified => "Claimed",
            ProviderVerificationState.Pending => "Submitted",
            _ => state.ToString()
        });
        licence.EvidenceMediaId.Should().NotBeNull();
    }

    /// <summary>A business whose only check, on its only licence, has reached one state.</summary>
    private static Provider CheckedAs(ProviderVerificationState state)
    {
        var provider = ProviderOwnershipTests.Register();
        var licence = ProviderCertificationId.New();
        var trustId = Guid.NewGuid();

        provider.AddCertification(ProviderCertification.Create(
            licence, "Food hygiene", "Southwark Council", evidenceMediaId: MediaId.From(Guid.NewGuid())).Value)
            .IsSuccess.Should().BeTrue();

        if (state == ProviderVerificationState.Unverified)
        {
            return provider;
        }

        provider.SubmitVerification(
            ProviderVerificationKind.Certification, ProviderVerificationId.New(), trustId, Owner, Now, licence)
            .IsSuccess.Should().BeTrue();

        if (state != ProviderVerificationState.Pending)
        {
            provider.ApplyVerificationOutcome(
                ProviderVerificationKind.Certification, state, Now, reasonCode: "SUSPECTED_FRAUD",
                reason: "The certificate has been altered.", trustVerificationId: trustId)
                .IsSuccess.Should().BeTrue();
        }

        return provider;
    }
}
