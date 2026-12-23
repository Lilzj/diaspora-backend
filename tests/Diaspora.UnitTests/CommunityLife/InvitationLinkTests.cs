using Diaspora.Modules.CommunityLife.Domain.Enums;
using Diaspora.Modules.CommunityLife.Domain.Errors;
using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.Modules.CommunityLife.Domain.Invitations;
using Diaspora.Modules.CommunityLife.Domain.Memberships;
using Diaspora.SharedKernel.Identity;
using Diaspora.SharedKernel.Results;
using FluentAssertions;
using Xunit;

namespace Diaspora.UnitTests.CommunityLife;

/// <summary>The invitation link and its code by themselves (22 Dec 2026).</summary>
public sealed class InvitationLinkTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Week = TimeSpan.FromDays(7);

    // ── The code ────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void A_code_is_found_again_from_what_somebody_pasted()
    {
        var code = InvitationCode.Generate();

        code.Value.Should().MatchRegex("^[0-9a-f]{32}$");
        code.Hash.Should().HaveLength(InvitationCode.HashLength).And.NotContain(code.Value);

        InvitationCode.TryParse($"  {code.Value.ToUpperInvariant()}\n")!.Hash.Should().Be(code.Hash);
        InvitationCode.Generate().Hash.Should().NotBe(code.Hash);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("0123456789abcdef0123456789abcde")]
    [InlineData("0123456789abcdef0123456789abcdef0")]
    [InlineData("0123456789abcdef0123456789abcdeg")]
    [InlineData("0123456789abcdef-123456789abcdef")]
    public void Anything_else_is_no_code(string? presented) =>
        InvitationCode.TryParse(presented).Should().BeNull();

    [Fact]
    public void A_code_written_to_a_log_is_not_the_code()
    {
        var code = InvitationCode.Generate();

        $"{code}".Should().NotContain(code.Value).And.NotContain(code.Hash);
    }

    // ── The link ────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void It_can_be_opened_until_the_moment_it_runs_out()
    {
        var link = Made();

        link.CanBeOpened(Now + Week - TimeSpan.FromTicks(1)).IsSuccess.Should().BeTrue();
        link.CanBeOpened(Now + Week).Error.Should().Be(CommunityLifeErrors.InvitationExpired);
        link.Use(UserId.New(), Now + Week).Error.Should().Be(CommunityLifeErrors.InvitationExpired);
        link.UsedAt.Should().BeNull();
    }

    [Fact]
    public void It_is_used_once_and_says_by_whom()
    {
        var link = Made();
        var first = UserId.New();
        var revision = link.Revision;

        link.Use(first, Now).IsSuccess.Should().BeTrue();
        link.Revision.Should().BeGreaterThan(revision, "the revision is what refuses a second at the same moment");

        link.Use(UserId.New(), Now).Error.Should().Be(CommunityLifeErrors.InvitationUsed);
        link.UsedByUserId.Should().Be(first);

        // Used stays used, however long ago it would have run out.
        link.CanBeOpened(Now + Week).Error.Should().Be(CommunityLifeErrors.InvitationUsed);
    }

    [Fact]
    public void It_can_be_cancelled_until_somebody_opens_it()
    {
        var cancelled = Made();
        cancelled.Cancel(Now).IsSuccess.Should().BeTrue();
        cancelled.CanBeOpened(Now).Error.Should().Be(CommunityLifeErrors.InvitationCancelled);
        cancelled.Cancel(Now.AddHours(1)).IsSuccess.Should().BeTrue("what was asked for is true already");
        cancelled.CancelledAt.Should().Be(Now);

        var used = Made();
        used.Use(UserId.New(), Now);
        used.Cancel(Now).Error.Should().Be(CommunityLifeErrors.InvitationLinkOpened);
        used.CancelledAt.Should().BeNull();

        var expired = Made();
        expired.Cancel(Now + Week).IsSuccess.Should().BeTrue();
        expired.CancelledAt.Should().BeNull("it ended by itself");
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("   ", null)]
    [InlineData("  Kofi ", "Kofi")]
    public void A_label_is_optional(string? given, string? kept) => Made(given).Label.Should().Be(kept);

    // ── Inviting somebody back ──────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(MembershipStatus.Left)]
    [InlineData(MembershipStatus.Rejected)]
    public void Somebody_invited_back_is_offered_the_role_of_today_by_whoever_asked_today(MembershipStatus ended)
    {
        var inviter = UserId.New();
        var membership = Membership(MembershipRole.Administrator, ended);

        membership.InviteAgain(MembershipRole.Member, Guid.NewGuid(), Now, inviter).IsSuccess.Should().BeTrue();

        membership.Status.Should().Be(MembershipStatus.Invited);
        membership.Role.Should().Be(MembershipRole.Member);
        membership.InvitedBy.Should().Be(inviter);
        membership.History.Should().ContainSingle(entry =>
            entry.Status == MembershipStatus.Invited && entry.Role == MembershipRole.Member);
    }

    [Theory]
    [InlineData(MembershipStatus.Active)]
    [InlineData(MembershipStatus.Removed)]
    public void Nobody_else_is_invited_back_and_the_refusal_changes_nothing(MembershipStatus status)
    {
        var membership = Membership(MembershipRole.Administrator, status);
        var revision = membership.Revision;

        membership.InviteAgain(MembershipRole.Member, Guid.NewGuid(), Now, UserId.New()).Error
            .Should().Be(CommunityLifeErrors.MembershipTransitionInvalid);

        membership.Role.Should().Be(MembershipRole.Administrator);
        membership.InvitedBy.Should().BeNull();
        membership.Revision.Should().Be(revision);
    }

    private static OrganizationInvitationLink Made(string? label = null) =>
        OrganizationInvitationLink.Create(
            OrganizationInvitationLinkId.New(),
            OrganizationId.New(),
            InvitationCode.Generate(),
            UserId.New(),
            label,
            Now,
            Week);

    private static OrganizationMembership Membership(MembershipRole role, MembershipStatus status)
    {
        var opened = status == MembershipStatus.Rejected ? MembershipStatus.Requested : MembershipStatus.Active;

        var membership = OrganizationMembership.Open(
            OrganizationMembershipId.New(),
            OrganizationId.New(),
            UserId.New(),
            opened,
            role,
            Guid.NewGuid(),
            Now.AddDays(-2)).Value;

        if (status != opened)
        {
            membership.MoveTo(status, Guid.NewGuid(), Now.AddDays(-1)).IsSuccess.Should().BeTrue();
        }

        return membership;
    }
}
