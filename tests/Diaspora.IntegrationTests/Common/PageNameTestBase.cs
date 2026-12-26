using System.Net;
using System.Net.Http.Json;
using Diaspora.Modules.Trust.Domain;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Diaspora.IntegrationTests.Common;

/// <summary>
/// The name on a page, and the person who reads it before the page gets its badge (the owner, 24 Dec 2026).
/// <para>
/// A badge says that Trust stands behind a page, and what a reader sees of the page is its name. So a check covers the
/// name its reviewer saw. A page that shows another one waits until somebody has read that one too, and nobody sends
/// their papers again for it.
/// </para>
/// <para>
/// A landlord and a seller keep this rule in two modules that may not know each other. Every test here runs for both.
/// </para>
/// </summary>
public abstract class PageNameTestBase : TrustOutcomeTestBase
{
    protected const string TradingName = "Harbour House";
    protected const string NextName = "Quayside Corner";
    protected const string RegisteredName = "Rose Hill Holdings Ltd";

    /// <summary>What somebody sends whose papers have been read.</summary>
    protected static readonly object Nothing = new { };

    protected PageNameTestBase(CustomWebApplicationFactory factory) : base(factory) { }

    /// <summary>A page that shows a name its owner chose.</summary>
    protected sealed record NamedPage(Guid Id, Person Owner, bool IsBusiness);

    // ── What each module fills in ────────────────────────────────────────────────────────────

    /// <summary>What Trust calls such a page.</summary>
    protected abstract string PageKind { get; }

    /// <summary>What a reader sees at the top of a business's page.</summary>
    protected abstract string Shown(string name, string registeredName);

    protected abstract Task<Guid> RegisterAsync(Person owner, string name, bool isBusiness, string? registeredName);

    /// <summary>Changes the name on the page, and the registered one when it is given.</summary>
    protected abstract Task<HttpResponseMessage> RenameAsync(NamedPage page, string name, string? registeredName = null);

    /// <summary>Changes what the owner says about themselves, and no name.</summary>
    protected abstract Task<HttpResponseMessage> DescribeAsync(NamedPage page, string name, string bio);

    /// <summary>Asks for the badge from the page.</summary>
    protected abstract Task<HttpResponseMessage> AskAsync(NamedPage page, object sent);

    /// <summary>How the check stands, as its owner is told: Unverified, Pending, Verified, Rejected or Revoked.</summary>
    protected abstract Task<string> StateAsync(NamedPage page);

    /// <summary>The badge, as anybody is shown it. Null without one.</summary>
    protected abstract Task<string?> BadgeAsync(NamedPage page);

    // ── A page in one's own name, or in another ──────────────────────────────────────────────

    /// <summary>They sent their papers once. A name needs none, and nobody is asked for a selfie twice.</summary>
    [Fact]
    public async Task A_page_under_another_name_waits_until_a_reviewer_has_read_it()
    {
        var page = await OpenAsync(TradingName);
        await DecideAsync(await AskAboutThemselvesAsync(page.Owner), Approve);

        await SucceededAsync(await AskAsync(page, Nothing));

        await ShouldWaitAsync(page);

        var name = await CheckAsync(await NewestCheckOnAsync(page.Id));
        name.Type.ToString().Should().Be("PageName");
        name.UserId.Value.Should().Be(page.Owner.Id);
        name.Documents.Should().BeEmpty();
        name.SelfieStorageKey.Should().BeNull();

        await DecideAsync(name.Id.Value, Approve);

        (await BadgeAsync(page)).Should().Be("Identity", "that is the check behind the page");
        (await StateAsync(page)).Should().Be("Verified");
    }

    /// <summary>The reviewer had this very name beside the passport.</summary>
    [Fact]
    public async Task A_page_in_the_name_that_was_checked_waits_for_nobody()
    {
        var page = await OpenAsync(OwnName);
        await DecideAsync(await AskAboutThemselvesAsync(page.Owner), Approve);

        await SucceededAsync(await AskAsync(page, Nothing));

        (await BadgeAsync(page)).Should().Be("Identity");
        (await ChecksOnAsync(page)).Should().BeEmpty();
    }

    /// <summary>Whoever reads the papers may never hear of the page, so its name is asked about afterwards.</summary>
    [Theory]
    [InlineData("the Trust Centre")]
    [InlineData("this page")]
    public async Task The_name_is_read_once_the_person_has_been_checked(string sentFrom)
    {
        var page = await OpenAsync(TradingName);

        if (sentFrom == "the Trust Centre")
        {
            await AskAboutThemselvesAsync(page.Owner);
        }

        await SucceededAsync(await AskAsync(page, new
        {
            evidenceMediaIds = new[] { await page.Owner.Client.UploadIdentityPhotoAsync() },
            selfieMediaId = await page.Owner.Client.UploadIdentityPhotoAsync()
        }));
        await ShouldWaitAsync(page);
        (await ChecksOnAsync(page)).Should().BeEmpty("one check at a time, and theirs is still open");

        await DecideAsync(await IdentityOfAsync(page.Owner), Approve);
        await ShouldWaitAsync(page);

        await DecideAsync(await NewestCheckOnAsync(page.Id), Approve);
        (await BadgeAsync(page)).Should().Be("Identity");
    }

    /// <summary>What a reviewer held beside the passport is what they were called that day.</summary>
    [Fact]
    public async Task A_name_somebody_has_taken_since_they_were_checked_is_read_as_well()
    {
        var page = await OpenAsync(TradingName);
        await DecideAsync(await AskAboutThemselvesAsync(page.Owner), Approve);
        await TakeTheNameAsync(page.Owner, TradingName);

        await SucceededAsync(await AskAsync(page, Nothing));

        await ShouldWaitAsync(page);
    }

    /// <summary>
    /// Checks began to keep the name they were sent under on 24 Dec 2026. Nobody can say what the reviewer of an older one
    /// read, and its papers may be gone, so they can ask for a document.
    /// </summary>
    [Fact]
    public async Task A_check_that_kept_no_name_speaks_for_none()
    {
        var page = await OpenAsync(OwnName);
        var identity = await AskAboutThemselvesAsync(page.Owner);
        await DecideAsync(identity, Approve);
        await ForgetTheNameOnAsync(identity);

        await SucceededAsync(await AskAsync(page, Nothing));

        await ShouldWaitAsync(page);
        var name = await NewestCheckOnAsync(page.Id);
        (await ReadSheetAsync(await ReviewerAsync(), name)).ProvenBy.Should().Be(
            new Proof { VerificationId = identity, Type = "Identity", Name = null });

        await DecideAsync(name, Approve);

        (await BadgeAsync(page)).Should().Be("Identity");
    }

    [Fact]
    public async Task Asking_again_while_a_name_is_being_read_is_refused()
    {
        var page = await WaitForItsNameAsync();
        var name = await NewestCheckOnAsync(page.Id);

        var again = await AskAsync(page, Nothing);

        again.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await again.Content.ReadAsStringAsync()).Should().Contain("verification.already-pending");
        (await ChecksOnAsync(page)).Should().Equal(name);
        await ShouldWaitAsync(page);
    }

    // ── Changing the name ────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_new_name_takes_the_badge_off_until_somebody_has_read_it()
    {
        var page = await VerifiedAsync(TradingName);

        await SucceededAsync(await RenameAsync(page, NextName));

        await ShouldWaitAsync(page);
        var name = await CheckAsync(await NewestCheckOnAsync(page.Id));
        name.Type.ToString().Should().Be("PageName");
        name.Documents.Should().BeEmpty("their papers have been read");

        await DecideAsync(name.Id.Value, Approve);

        (await BadgeAsync(page)).Should().Be("Identity");
    }

    [Fact]
    public async Task Going_back_to_a_name_that_was_read_keeps_the_badge()
    {
        var page = await VerifiedAsync(TradingName);
        await SucceededAsync(await RenameAsync(page, NextName));
        await ShouldWaitAsync(page);
        await DecideAsync(await NewestCheckOnAsync(page.Id), Approve);
        var read = await ChecksOnAsync(page);

        foreach (var known in new[] { TradingName, NextName, OwnName })
        {
            await SucceededAsync(await RenameAsync(page, known));

            (await BadgeAsync(page)).Should().Be("Identity", $"a reviewer has read {known}");
        }

        (await ChecksOnAsync(page)).Should().BeEquivalentTo(read, "nobody is asked to read a name twice");
    }

    /// <summary>Nobody has to read the name they gave up again.</summary>
    [Fact]
    public async Task Somebody_who_changes_their_mind_has_the_badge_back_at_once()
    {
        var page = await VerifiedAsync(TradingName);
        await SucceededAsync(await RenameAsync(page, NextName));
        await ShouldWaitAsync(page);
        var next = await NewestCheckOnAsync(page.Id);

        await SucceededAsync(await RenameAsync(page, TradingName));

        (await BadgeAsync(page)).Should().Be("Identity");
        (await CheckAsync(next)).Status.Should().Be(VerificationStatus.Expired);
    }

    [Fact]
    public async Task A_change_that_leaves_the_name_alone_leaves_the_badge()
    {
        var page = await VerifiedAsync(TradingName);
        var read = await ChecksOnAsync(page);

        await SucceededAsync(await DescribeAsync(page, TradingName, "Open on Saturdays."));

        (await BadgeAsync(page)).Should().Be("Identity");
        (await ChecksOnAsync(page)).Should().BeEquivalentTo(read);
    }

    /// <summary>A capital letter can make another name of it, so it is read as one.</summary>
    [Fact]
    public async Task Another_spelling_is_another_name()
    {
        var page = await VerifiedAsync(TradingName);

        await SucceededAsync(await RenameAsync(page, TradingName.ToUpperInvariant()));

        await ShouldWaitAsync(page);
    }

    /// <summary>Nobody has to read a name that no page shows any more, and its owner is told nothing about it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_name_that_is_gone_leaves_the_reviewers_list(bool isOnAReviewersDesk)
    {
        var page = await WaitForItsNameAsync();
        var gone = await NewestCheckOnAsync(page.Id);

        if (isOnAReviewersDesk)
        {
            await TakeAsync(gone);
        }

        await SucceededAsync(await RenameAsync(page, NextName));
        await Factory.DrainOutboxAsync();

        await ShouldWaitAsync(page);
        var next = await NewestCheckOnAsync(page.Id);
        next.Should().NotBe(gone);
        (await CheckAsync(gone)).Status.Should().Be(VerificationStatus.Expired);
        (await NoticesAsync(page.Owner, gone)).Should().BeEmpty("nobody has answered it");
        (await (await ReviewerAsync()).Client.PostAsJsonAsync($"{Verifications}/{gone}/review", Approve, JsonOptions))
            .StatusCode.Should().Be(HttpStatusCode.Conflict, "the page shows another name now");

        await DecideAsync(next, Approve);

        (await BadgeAsync(page)).Should().Be("Identity");
    }

    [Fact]
    public async Task An_approval_of_the_last_name_says_nothing_about_the_next()
    {
        var page = await WaitForItsNameAsync();

        await DecideAsync(await NewestCheckOnAsync(page.Id), Approve, meanwhile: async () =>
            await SucceededAsync(await RenameAsync(page, NextName)));

        await ShouldWaitAsync(page);

        await DecideAsync(await NewestCheckOnAsync(page.Id), Approve);

        (await BadgeAsync(page)).Should().Be("Identity");
    }

    // ── What a reviewer may answer ───────────────────────────────────────────────────────────

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_refused_name_can_be_asked_about_again_or_changed(bool isChanged)
    {
        var page = await WaitForItsNameAsync();
        var refused = await NewestCheckOnAsync(page.Id);
        await DecideAsync(refused, Refuse);

        (await StateAsync(page)).Should().Be("Rejected");
        (await BadgeAsync(page)).Should().BeNull();

        await SucceededAsync(isChanged ? await RenameAsync(page, NextName) : await AskAsync(page, Nothing));

        await ShouldWaitAsync(page);
        var next = await NewestCheckOnAsync(page.Id);
        next.Should().NotBe(refused, "a decided case is never looked at again");

        await DecideAsync(next, Approve);

        (await BadgeAsync(page)).Should().Be("Identity");
    }

    /// <summary>
    /// A name refused as a fraud counts against whoever chose it. It stops when that name is approved after all, and
    /// another one that is in order says nothing about it.
    /// </summary>
    [Fact]
    public async Task A_refused_name_is_answered_by_that_name_and_by_no_other()
    {
        var page = await WaitForItsNameAsync();
        await DecideAsync(await NewestCheckOnAsync(page.Id), Refuse);
        (await RiskAsync(page.Owner)).Should().Contain(RiskFactor.Failed_Verification);

        await SucceededAsync(await RenameAsync(page, NextName));
        await DecideAsync(await NewestCheckOnAsync(page.Id), Approve);
        (await BadgeAsync(page)).Should().Be("Identity");
        (await RiskAsync(page.Owner)).Should().Contain(RiskFactor.Failed_Verification);

        await SucceededAsync(await RenameAsync(page, TradingName));
        await SucceededAsync(await AskAsync(page, Nothing));
        await DecideAsync(await NewestCheckOnAsync(page.Id), Approve);
        (await BadgeAsync(page)).Should().Be("Identity");
        (await RiskAsync(page.Owner)).Should().BeEmpty();
    }

    /// <summary>Their own name was read with their passport, so there is nothing left to ask.</summary>
    [Fact]
    public async Task Somebody_whose_name_is_refused_can_go_back_to_their_own()
    {
        var page = await WaitForItsNameAsync();
        await DecideAsync(await NewestCheckOnAsync(page.Id), Refuse);

        await SucceededAsync(await RenameAsync(page, OwnName));

        (await BadgeAsync(page)).Should().Be("Identity");
    }

    [Fact]
    public async Task What_the_reviewer_of_a_name_asks_for_is_sent_from_the_page()
    {
        var page = await WaitForItsNameAsync();
        var name = await NewestCheckOnAsync(page.Id);
        await DecideAsync(name, AskForMore);
        await ShouldWaitAsync(page);

        (await AskAsync(page, Nothing)).StatusCode.Should().Be(
            HttpStatusCode.Conflict, "that brings the reviewer nothing");

        var paper = await page.Owner.Client.UploadIdentityPhotoAsync();
        await SucceededAsync(await AskAsync(page, Papers((paper, "Passport"))));

        var check = await CheckAsync(name);
        check.Status.Should().Be(VerificationStatus.Pending, "it is with the reviewer again");
        check.Documents.Single().MediaId.Should().Be(paper);
        (await ChecksOnAsync(page)).Should().Equal(name);

        await DecideAsync(name, Approve);

        (await BadgeAsync(page)).Should().Be("Identity");
    }

    [Fact]
    public async Task A_name_that_is_approved_in_part_earns_no_badge_yet()
    {
        var page = await WaitForItsNameAsync();
        var name = await NewestCheckOnAsync(page.Id);

        await DecideAsync(name, ApproveInPart);

        (await StateAsync(page)).Should().Be("Unverified", "it has been decided, so it is not pending");
        (await BadgeAsync(page)).Should().BeNull();

        await DecideAsync(name, Approve);

        (await BadgeAsync(page)).Should().Be("Identity");
    }

    // ── When something is withdrawn ──────────────────────────────────────────────────────────

    /// <summary>A name says nothing about who is behind it. Once somebody is again, it has been read.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_badge_goes_with_the_identity_check(bool nameIsRead)
    {
        var page = await WaitForItsNameAsync();
        var name = await NewestCheckOnAsync(page.Id);

        if (nameIsRead)
        {
            await DecideAsync(name, Approve);
            (await BadgeAsync(page)).Should().Be("Identity");
        }

        await DecideAsync(await IdentityOfAsync(page.Owner), Withdraw);

        (await StateAsync(page)).Should().Be("Revoked");
        (await BadgeAsync(page)).Should().BeNull();

        if (!nameIsRead)
        {
            await DecideAsync(name, Approve);

            (await StateAsync(page)).Should().Be("Revoked", "nobody stands behind it");
            (await BadgeAsync(page)).Should().BeNull();
        }

        await DecideAsync(await AskAboutThemselvesAsync(page.Owner), Approve);

        (await BadgeAsync(page)).Should().Be("Identity");
        (await ChecksOnAsync(page)).Should().Equal(name);
    }

    [Fact]
    public async Task The_badge_goes_with_the_check_on_the_name()
    {
        var page = await VerifiedAsync(TradingName);
        var name = await NewestCheckOnAsync(page.Id);

        await DecideAsync(name, Withdraw);

        (await StateAsync(page)).Should().Be("Revoked");
        (await BadgeAsync(page)).Should().BeNull();

        await SucceededAsync(await AskAsync(page, Nothing));

        await ShouldWaitAsync(page);
        (await NewestCheckOnAsync(page.Id)).Should().NotBe(name);
    }

    /// <summary>A refusal and a withdrawal can overtake each other on their way to the page.</summary>
    [Fact]
    public async Task The_order_of_the_news_about_a_name_changes_nothing()
    {
        var page = await WaitForItsNameAsync();
        var name = await NewestCheckOnAsync(page.Id);
        var identity = await IdentityOfAsync(page.Owner);

        await DecideAsync(identity, Withdraw, meanwhile: () => DecideAsync(name, Refuse));

        (await StateAsync(page)).Should().Be("Revoked", "nobody stands behind it");
        (await BadgeAsync(page)).Should().BeNull();
    }

    // ── What the reviewer reads ──────────────────────────────────────────────────────────────

    /// <summary>
    /// Whoever stands behind the page is named as they were on their own check. Its papers may be gone: files are
    /// deleted thirty days after the answer.
    /// </summary>
    [Fact]
    public async Task The_reviewer_sees_the_name_and_who_stands_behind_it()
    {
        var page = await WaitForItsNameAsync();
        var name = await NewestCheckOnAsync(page.Id);

        var reviewer = await ReadSheetAsync(await ReviewerAsync(), name);
        var owner = await ReadSheetAsync(page.Owner, name);

        reviewer.Verification.Should().Be(
            new About { SubjectType = PageKind, SubjectId = page.Id, SubjectName = TradingName });
        reviewer.ProvenBy.Should().Be(new Proof
        {
            VerificationId = await IdentityOfAsync(page.Owner),
            Type = "Identity",
            Name = OwnName
        });
        reviewer.WhatProvesIt.Should().NotBeNullOrWhiteSpace();

        owner.Verification.Should().Be(reviewer.Verification);
        owner.WhatProvesIt.Should().Be(reviewer.WhatProvesIt, "both are told the same");
        owner.ProvenBy.Should().BeNull("they are not reviewing anything");
    }

    // ── Businesses ───────────────────────────────────────────────────────────────────────────

    /// <summary>The papers carry the registered name and the page carries the other, so the reviewer gets both.</summary>
    [Fact]
    public async Task The_names_of_a_business_are_read_with_its_papers()
    {
        var page = await OpenAsync(TradingName, isBusiness: true, RegisteredName);
        await SucceededAsync(await AskAsync(page, await EvidenceAsync(page.Owner)));
        var business = await NewestCheckOnAsync(page.Id);

        (await ReadSheetAsync(await ReviewerAsync(), business)).SubjectDetails
            .Should().Contain(RegisteredName).And.Contain(TradingName);

        await DecideAsync(business, Approve);

        (await BadgeAsync(page)).Should().Be("Business");
        (await ChecksOnAsync(page)).Should().Equal(business);
    }

    /// <summary>"; " stands between two details, and some details are words that whoever asks has written.</summary>
    [Fact]
    public async Task A_value_is_never_read_as_another_detail()
    {
        var page = await OpenAsync(TradingName, isBusiness: true, "Rose Hill; registrationNumber=1234");
        await SucceededAsync(await AskAsync(page, await EvidenceAsync(page.Owner)));

        var sheet = await ReadSheetAsync(await ReviewerAsync(), await NewestCheckOnAsync(page.Id));

        var details = sheet.SubjectDetails!.Split("; ");
        details.Should().OnlyContain(detail => detail.Contains('='));
        details.Should().NotContain(detail => detail.StartsWith("registrationNumber=", StringComparison.Ordinal));
        details.Should().Contain(
            detail => detail.EndsWith("Name=Rose Hill;\u00A0registrationNumber=1234", StringComparison.Ordinal),
            "nothing they wrote is lost");
    }

    [Fact]
    public async Task A_business_with_a_new_name_sends_no_papers_again()
    {
        var page = await VerifiedBusinessAsync();
        var business = await NewestCheckOnAsync(page.Id);

        await SucceededAsync(await RenameAsync(page, NextName, RegisteredName));

        await ShouldWaitAsync(page);
        var name = await CheckAsync(await NewestCheckOnAsync(page.Id));
        name.Type.ToString().Should().Be("PageName");
        name.Documents.Should().BeEmpty();

        var sheet = await ReadSheetAsync(await ReviewerAsync(), name.Id.Value);
        sheet.Verification.SubjectName.Should().Be(Shown(NextName, RegisteredName));
        sheet.SubjectDetails.Should().Contain(RegisteredName).And.Contain(NextName);
        sheet.ProvenBy.Should().Be(new Proof
        {
            VerificationId = business,
            Type = "Business",
            Name = Shown(TradingName, RegisteredName)
        });

        await DecideAsync(name.Id.Value, Approve);

        (await BadgeAsync(page)).Should().Be("Business", "that is the check behind the page");

        await DecideAsync(business, Withdraw);

        (await StateAsync(page)).Should().Be("Revoked");
        (await BadgeAsync(page)).Should().BeNull();
    }

    /// <summary>Its reviewer had the name it was sent under.</summary>
    [Fact]
    public async Task A_business_that_changes_its_name_while_it_is_checked_waits_for_the_new_one()
    {
        var page = await OpenAsync(TradingName, isBusiness: true, RegisteredName);
        await SucceededAsync(await AskAsync(page, await EvidenceAsync(page.Owner)));
        var business = await NewestCheckOnAsync(page.Id);
        await SucceededAsync(await RenameAsync(page, NextName, RegisteredName));

        await DecideAsync(business, Approve);

        await ShouldWaitAsync(page);
        var name = await NewestCheckOnAsync(page.Id);
        name.Should().NotBe(business);

        await DecideAsync(name, Approve);

        (await BadgeAsync(page)).Should().Be("Business");
    }

    /// <summary>Papers for a name go to whoever reads the name. The business itself has been checked.</summary>
    [Fact]
    public async Task What_a_business_sends_for_a_refused_name_goes_to_its_next_reader()
    {
        var page = await VerifiedBusinessAsync();
        await SucceededAsync(await RenameAsync(page, NextName, RegisteredName));
        await ShouldWaitAsync(page);
        await DecideAsync(await NewestCheckOnAsync(page.Id), Refuse);

        await SucceededAsync(await AskAsync(page, await PapersAsync(page.Owner, "BusinessRegistration")));

        await ShouldWaitAsync(page);
        var name = await CheckAsync(await NewestCheckOnAsync(page.Id));
        name.Type.ToString().Should().Be("PageName");
        name.Documents.Should().ContainSingle();

        await DecideAsync(name.Id.Value, Approve);

        (await BadgeAsync(page)).Should().Be("Business");
    }

    // ── The steps these tests share ──────────────────────────────────────────────────────────

    protected async Task<NamedPage> OpenAsync(string name, bool isBusiness = false, string? registeredName = null)
    {
        var owner = await MemberAsync();

        return new NamedPage(await RegisterAsync(owner, name, isBusiness, registeredName), owner, isBusiness);
    }

    /// <summary>A page whose owner has been checked, and whose name has not been read.</summary>
    protected async Task<NamedPage> WaitForItsNameAsync()
    {
        var page = await OpenAsync(TradingName);
        await DecideAsync(await AskAboutThemselvesAsync(page.Owner), Approve);
        await SucceededAsync(await AskAsync(page, Nothing));
        await ShouldWaitAsync(page);

        return page;
    }

    /// <summary>A page with a badge, under a name that is not the owner's own.</summary>
    protected async Task<NamedPage> VerifiedAsync(string name)
    {
        var page = await OpenAsync(name);
        await DecideAsync(await AskAboutThemselvesAsync(page.Owner), Approve);
        await SucceededAsync(await AskAsync(page, Nothing));
        await ShouldWaitAsync(page);
        await DecideAsync(await NewestCheckOnAsync(page.Id), Approve);
        (await BadgeAsync(page)).Should().Be("Identity");

        return page;
    }

    protected async Task<NamedPage> VerifiedBusinessAsync()
    {
        var page = await OpenAsync(TradingName, isBusiness: true, RegisteredName);
        await SucceededAsync(await AskAsync(page, await EvidenceAsync(page.Owner)));
        await DecideAsync(await NewestCheckOnAsync(page.Id), Approve);
        (await BadgeAsync(page)).Should().Be("Business");

        return page;
    }

    protected async Task ShouldWaitAsync(NamedPage page)
    {
        (await BadgeAsync(page)).Should().BeNull("nobody has read the name it shows");
        (await StateAsync(page)).Should().Be("Pending");
    }

    /// <summary>Every check Trust holds on the page itself.</summary>
    protected Task<List<Guid>> ChecksOnAsync(NamedPage page) =>
        Factory.ReadAsync(async db =>
            (await db.Set<VerificationRequest>().AsNoTracking()
                .Where(request => request.SubjectId == page.Id)
                .Select(request => request.Id)
                .ToListAsync())
            .ConvertAll(id => id.Value));

    /// <summary>Makes a check look like one from before checks kept a name.</summary>
    private Task ForgetTheNameOnAsync(Guid verificationId) =>
        Factory.ChangeAsync(db => db.Set<VerificationRequest>()
            .Where(request => request.Id == VerificationRequestId.From(verificationId))
            .ExecuteUpdateAsync(row => row.SetProperty(request => request.SubjectName, (string?)null)));

    /// <summary>The newest check on who somebody is.</summary>
    protected async Task<Guid> IdentityOfAsync(Person person)
    {
        var member = UserId.From(person.Id);
        var checks = await Factory.ReadAsync(db => db.Set<VerificationRequest>().AsNoTracking()
            .Where(request => request.UserId == member && request.Type == VerificationType.Identity)
            .ToListAsync());

        return checks.MaxBy(request => request.SubmittedAt)!.Id.Value;
    }
}
