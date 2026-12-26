using Diaspora.Contracts.Trust.V1.Verification;
using Diaspora.Domain.Abstractions;
using Diaspora.Modules.Trust.Application.Services;
using Diaspora.Modules.Trust.Domain;
using Diaspora.Modules.Trust.Domain.Events;
using Diaspora.Modules.Trust.Extensibility.Handlers;
using Diaspora.Modules.Trust.Persistence;
using Diaspora.SharedKernel.Identity;
using Diaspora.UnitTests.Common;
using FluentAssertions;
using NSubstitute;
using Xunit;

namespace Diaspora.UnitTests.Trust;

/// <summary>What a module is told when it asks whether somebody has read the name on a page — 24 Dec 2026.</summary>
public sealed class PageNameChecksTests
{
    private const string Shown = "Harbour House";

    private static readonly DateTimeOffset Now = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);

    private static readonly UserId Owner = UserId.From(Guid.NewGuid());
    private static readonly UserId Reviewer = UserId.From(Guid.NewGuid());
    private static readonly Guid Page = Guid.NewGuid();

    private readonly IVerificationRequestRepository _verifications = Substitute.For<IVerificationRequestRepository>();
    private readonly IPageVerifications _pages = Substitute.For<IPageVerifications>();

    public PageNameChecksTests()
    {
        OnTheOwner();
        OnThePage();
    }

    // ── What an approval covers ──────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(VerificationType.Business)]
    [InlineData(VerificationType.PageName)]
    public async Task An_approval_on_the_page_covers_the_name_it_was_given_under(VerificationType kind)
    {
        var check = Granted(kind, Shown);
        OnThePage(check);

        (await FindAsync(Shown))!.State.Should().Be(PageNameState.Read);
        (await FindAsync(Shown))!.VerificationId.Should().Be(check.Id.Value);
        (await FindAsync("HARBOUR HOUSE")).Should().BeNull("that is another name");
    }

    /// <summary>Their passport lay beside the name they had that day.</summary>
    [Fact]
    public async Task An_identity_check_covers_the_name_of_the_person()
    {
        OnTheOwner(Granted(VerificationType.Identity, "Amara Okafor", isOnAPage: false));

        (await FindAsync("Amara Okafor"))!.State.Should().Be(PageNameState.Read);
        (await FindAsync(Shown)).Should().BeNull();
    }

    /// <summary>Another kind of check on the person, or one on something else they run, compared no name with a passport.</summary>
    [Fact]
    public async Task No_other_check_of_theirs_covers_a_name()
    {
        OnTheOwner(
            Granted(VerificationType.Professional, Shown, isOnAPage: false),
            Granted(VerificationType.Identity, Shown));

        (await FindAsync(Shown)).Should().BeNull();
    }

    /// <summary>No name was kept until 24 Dec 2026, so nobody can say which one the reviewer had.</summary>
    [Fact]
    public async Task An_older_approval_covers_no_name()
    {
        OnThePage(Granted(VerificationType.Business, name: null));

        (await FindAsync(Shown)).Should().BeNull();
    }

    [Fact]
    public async Task An_approval_that_has_run_out_covers_nothing()
    {
        OnThePage(Granted(VerificationType.Business, Shown, expiresAt: Now.AddMinutes(-1)));

        (await FindAsync(Shown)).Should().BeNull();
    }

    // ── A name that was asked about ──────────────────────────────────────────────────────────

    public static TheoryData<string, PageNameState?> Histories => new()
    {
        { "waiting", PageNameState.Waiting },
        { "on somebody's desk", PageNameState.Waiting },
        { "asked for more", PageNameState.Waiting },
        { "refused", PageNameState.Refused },
        { "refused and appealed", PageNameState.Refused },
        { "approved in part", PageNameState.AcceptedInPart },
        { "withdrawn", PageNameState.Withdrawn },
        { "taken back", null }
    };

    [Theory]
    [MemberData(nameof(Histories))]
    public async Task How_far_the_reading_has_come(string history, PageNameState? state)
    {
        OnThePage(AskedAbout(history));

        (await FindAsync(Shown))?.State.Should().Be(state);
    }

    [Fact]
    public async Task The_newest_question_counts_until_one_is_approved()
    {
        var refused = AskedAbout("refused", askedAt: Now.AddDays(-9));
        var waiting = AskedAbout("waiting", askedAt: Now.AddDays(-1));
        OnThePage(refused, waiting);

        (await FindAsync(Shown))!.VerificationId.Should().Be(waiting.Id.Value);

        var approved = Granted(VerificationType.PageName, Shown, askedAt: Now.AddDays(-20));
        OnThePage(refused, waiting, approved);

        (await FindAsync(Shown))!.VerificationId.Should().Be(approved.Id.Value);
    }

    /// <summary>The page is told of it in the reviewer's own words, and when it was decided.</summary>
    [Fact]
    public async Task A_refusal_comes_with_its_reason()
    {
        var refused = AskedAbout("refused");
        OnThePage(refused);

        (await FindAsync(Shown)).Should().Be(new PageNameCheck
        {
            VerificationId = refused.Id.Value,
            State = PageNameState.Refused,
            At = refused.ReviewedAt!.Value,
            Reason = "That is another business."
        });
    }

    // ── A name that is gone ──────────────────────────────────────────────────────────────────

    /// <summary>Nobody is told: not the member, not a module, and nobody has decided anything.</summary>
    [Theory]
    [InlineData("waiting")]
    [InlineData("on somebody's desk")]
    [InlineData("asked for more")]
    public void A_question_can_be_taken_back_until_it_is_answered(string history)
    {
        var check = AskedAbout(history);
        check.ClearDomainEvents();

        check.TakeBack(PageNameChecks.NameIsGone, Now);

        check.Status.Should().Be(VerificationStatus.Expired);
        check.RejectionReason.Should().BeNull();
        check.RejectionDetails.Should().Be(PageNameChecks.NameIsGone);
        check.DomainEvents.Should().OnlyContain(
            happened => happened is VerificationStatusChangedDomainEvent, "no module listens to that one");
    }

    // ── Who stands behind the page ───────────────────────────────────────────────────────────

    [Fact]
    public async Task The_reviewer_of_a_name_is_told_of_the_check_behind_the_page()
    {
        var name = AskedAbout("waiting");
        var identity = Granted(VerificationType.Identity, "Amara Okafor", isOnAPage: false);
        OnTheOwner(identity);

        (await Checks().FindProofAsync(name)).Should().Be(identity);

        var business = Granted(VerificationType.Business, Shown);
        HasPassed(business, Granted(VerificationType.PageName, "Quayside"));

        (await Checks().FindProofAsync(name)).Should().Be(business, "the page has one of its own");
        (await Checks().FindProofAsync(business)).Should().BeNull("that one is not about a name");
    }

    // ── What has to be sent ──────────────────────────────────────────────────────────────────

    [Fact]
    public void A_name_needs_no_papers_and_has_to_be_there()
    {
        var handler = new PageNameVerificationHandler();

        handler.Validate(AskedAbout("waiting")).Should().BeEmpty();
        handler.Validate(VerificationRequest.Open(Owner, VerificationType.PageName, Now).WithSubject("LandlordProfile", Page))
            .Should().ContainSingle();
    }

    // ── The steps these tests share ──────────────────────────────────────────────────────────

    private PageNameChecks Checks() =>
        new(_verifications, _pages, Substitute.For<IUnitOfWork>(), new FakeClock(Now));

    private Task<PageNameCheck?> FindAsync(string name) => Checks().FindAsync(Page, name, Owner.Value);

    private void OnThePage(params VerificationRequest[] checks) =>
        _pages.ListOnAsync(Page, Arg.Any<CancellationToken>()).Returns(checks);

    private void HasPassed(params VerificationRequest[] checks) =>
        _pages.ListGrantedOnAsync(Page, Now, Arg.Any<CancellationToken>()).Returns(checks);

    private void OnTheOwner(params VerificationRequest[] checks) =>
        _verifications.ListGrantedAsync(Owner, Now, Arg.Any<CancellationToken>()).Returns(checks);

    private static VerificationRequest Granted(
        VerificationType kind,
        string? name,
        bool isOnAPage = true,
        DateTimeOffset? askedAt = null,
        DateTimeOffset? expiresAt = null)
    {
        var check = Ask(kind, name, isOnAPage, askedAt ?? Now.AddDays(-9));
        check.Approve(Reviewer, "Nadia Karim", notes: null, Now.AddDays(-8), expiresAt);

        return check;
    }

    private static VerificationRequest AskedAbout(string history, DateTimeOffset? askedAt = null)
    {
        var check = Ask(VerificationType.PageName, Shown, isOnAPage: true, askedAt ?? Now.AddDays(-2));

        switch (history)
        {
            case "on somebody's desk":
                check.Assign(Reviewer, Now);
                break;

            case "asked for more":
                check.RequestMoreInformation(Reviewer, "Nadia Karim", "Which paper shows it?", Now);
                break;

            case "refused" or "refused and appealed":
                check.Reject(
                    Reviewer,
                    "Nadia Karim",
                    VerificationRejectionReason.NAME_NOT_ACCEPTED,
                    "That is another business.",
                    Now.AddDays(-1));
                break;

            case "approved in part":
                check.PartiallyApprove(Reviewer, "Nadia Karim", "The register entry is missing.", notes: null, Now);
                break;

            case "withdrawn":
                check.Approve(Reviewer, "Nadia Karim", notes: null, Now.AddDays(-1), expiresAt: null);
                check.Revoke(Reviewer, "Nadia Karim", "It belongs to somebody else.", Now);
                break;

            case "taken back":
                check.TakeBack(PageNameChecks.NameIsGone, Now);
                break;
        }

        if (history == "refused and appealed")
        {
            check.MarkAppealed(Now);
        }

        return check;
    }

    private static VerificationRequest Ask(VerificationType kind, string? name, bool isOnAPage, DateTimeOffset at)
    {
        var check = VerificationRequest.Open(Owner, kind, at)
            .WithSubject(isOnAPage ? "LandlordProfile" : null, isOnAPage ? Page : null, name: name);
        check.Queue(at);

        return check;
    }
}
