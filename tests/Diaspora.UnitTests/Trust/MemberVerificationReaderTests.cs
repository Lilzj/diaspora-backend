using Diaspora.Contracts.Trust.V1.Verification;
using Diaspora.Modules.Trust.Application.Services;
using Diaspora.Modules.Trust.Domain;
using Diaspora.Modules.Trust.Persistence;
using Diaspora.SharedKernel.Identity;
using Diaspora.UnitTests.Common;
using FluentAssertions;
using NSubstitute;
using Xunit;

namespace Diaspora.UnitTests.Trust;

/// <summary>
/// What another module is told when it asks whether somebody, or a page, has been checked already — 24 Dec 2026.
/// </summary>
public sealed class MemberVerificationReaderTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);

    private static readonly UserId Member = UserId.From(Guid.NewGuid());

    /// <summary>Whatever they are verified for then lasts as long as it can.</summary>
    [Fact]
    public async Task Of_several_checks_the_one_that_stands_longest_is_named()
    {
        var longest = Passed(VerificationType.Identity, Now.AddDays(-9), Now.AddYears(5));

        var found = await FindAsync(
            "Identity",
            Passed(VerificationType.Identity, Now.AddDays(-1), Now.AddDays(30)),
            longest,
            Passed(VerificationType.Diaspora, Now, expiresAt: null));

        found.Should().Be(new StandingVerification
        {
            VerificationId = longest.Id.Value,
            VerificationType = "Identity",
            ApprovedAt = Now.AddDays(-9),
            ExpiresAt = Now.AddYears(5)
        });
    }

    /// <summary>A provider's identity is checked too, and the provider may be a company.</summary>
    [Fact]
    public async Task A_check_on_something_they_run_is_not_one_on_them() =>
        (await FindAsync(
            "Identity",
            Passed(VerificationType.Identity, Now, expiresAt: null).WithSubject("Provider", Guid.NewGuid())))
        .Should().BeNull();

    /// <summary>"None stands" would hide a misspelt name for ever.</summary>
    [Fact]
    public async Task A_kind_that_trust_does_not_know_is_an_error() =>
        await FluentActions.Awaiting(() => FindAsync("Passport")).Should().ThrowAsync<ArgumentException>();

    /// <summary>Homes and items were checked as organisations until 24 Dec 2026, so any kind counts.</summary>
    [Fact]
    public async Task Of_several_checks_on_a_page_the_one_that_stands_longest_is_named()
    {
        var longest = Passed(VerificationType.Organization, Now.AddDays(-9), expiresAt: null);

        var found = await FindOnPageAsync(
            Passed(VerificationType.HousingListing, Now.AddDays(-1), Now.AddDays(30)), longest);

        found.Should().Be(new StandingVerification
        {
            VerificationId = longest.Id.Value,
            VerificationType = "Organization",
            ApprovedAt = Now.AddDays(-9)
        });
    }

    [Fact]
    public async Task Nothing_stands_on_a_page_that_passed_no_check() =>
        (await FindOnPageAsync()).Should().BeNull();

    /// <summary>A name that was read says nothing about who runs the page.</summary>
    [Fact]
    public async Task A_check_on_the_name_of_a_page_is_not_one_on_the_page() =>
        (await FindOnPageAsync(Passed(VerificationType.PageName, Now.AddDays(-1), expiresAt: null))).Should().BeNull();

    private static Task<StandingVerification?> FindAsync(string kind, params VerificationRequest[] granted)
    {
        var verifications = Substitute.For<IVerificationRequestRepository>();
        verifications.ListGrantedAsync(Member, Now, Arg.Any<CancellationToken>()).Returns(granted);

        return new MemberVerificationReader(verifications, Substitute.For<IPageVerifications>(), new FakeClock(Now))
            .FindStandingAsync(Member.Value, kind);
    }

    private static Task<StandingVerification?> FindOnPageAsync(params VerificationRequest[] granted)
    {
        var page = Guid.NewGuid();
        var pages = Substitute.For<IPageVerifications>();
        pages.ListGrantedOnAsync(page, Now, Arg.Any<CancellationToken>()).Returns(granted);

        return new MemberVerificationReader(
                Substitute.For<IVerificationRequestRepository>(), pages, new FakeClock(Now))
            .FindStandingOnPageAsync(page);
    }

    private static VerificationRequest Passed(
        VerificationType type, DateTimeOffset approvedAt, DateTimeOffset? expiresAt)
    {
        var check = VerificationRequest.Open(Member, type, approvedAt.AddDays(-1));
        check.AttachDocument(VerificationDocumentType.Passport, "storage/key", approvedAt.AddDays(-1));
        check.Queue(approvedAt.AddDays(-1), TimeSpan.FromHours(48));
        check.Approve(UserId.From(Guid.NewGuid()), "Compliance", null, approvedAt, expiresAt);

        return check;
    }
}
