using System.Collections;
using System.Globalization;
using System.Linq.Expressions;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.Contracts.Community.V1.Events;
using Diaspora.Contracts.Content.V1.Events;
using Diaspora.Contracts.Events;
using Diaspora.Contracts.Identity.V1.Events;
using Diaspora.Contracts.Moderation.V1;
using Diaspora.Contracts.Moderation.V1.Events;
using Diaspora.Contracts.Trust.V1.Events;
using Diaspora.Domain.Abstractions;
using Diaspora.Domain.Identity.Repositories;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.Modules.CommunityLife.Domain.Organizations;
using Diaspora.Modules.Media.Domain.Assets;
using Diaspora.Modules.Media.Domain.ValueObjects;
using Diaspora.Modules.Media.Extensibility.Storage;
using Diaspora.Modules.Media.Options;
using Diaspora.Modules.Trust.Application.Moderation;
using Diaspora.Modules.Trust.Domain;
using Diaspora.Modules.Trust.Extensibility.Handlers;
using Diaspora.Modules.Trust.Infrastructure.Hosting;
using Diaspora.Modules.Trust.Infrastructure.Privacy;
using Diaspora.Modules.Trust.Persistence;
using Diaspora.Operations.Privacy;
using Diaspora.Persistence;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;
using Diaspora.SharedKernel.Primitives;
using Diaspora.SharedKernel.ValueObjects;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// Account erasure and data export reach what was checked, scored and written about a member — 23 Dec 2026, PR 6.
/// <para>
/// What was checked about them goes, with every document and selfie. What they had checked for somebody else stays: an
/// organisation keeps its badge, and keeps losing it when it should. What they reported and confirmed stays without
/// them, and what a complaint may need stays for a while.
/// </para>
/// </summary>
[Collection(CommunityCollection.Name)]
public sealed class TrustPrivacyTests : TrustOutcomeTestBase
{
    private const string Module = "Trust";
    private const string Root = "/api/v1/trust";
    private const string Organizations = "/api/v1/community-life/organizations";
    private const string Jobs = "/api/v1/jobs";
    private const string Nobody = "Deleted member";

    private const string Granted = "verifications of organisations, businesses and listings";
    private const string NeverGranted = Granted + " that were never granted";
    private const string RiskLine = "fraud-risk signals";
    private const string SafetyLine = "reports about what you published, and moderators' notes";

    private static readonly byte[] OnePixelPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    /// <summary>Two people on the staff. A download that names either of them is caught by it.</summary>
    private static readonly UserId Moderator = UserId.New();

    private static readonly UserId SecondModerator = UserId.New();

    public TrustPrivacyTests(CustomWebApplicationFactory factory) : base(factory) { }

    // ── The receipt ──────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Every_record_ends_the_way_the_receipt_says_and_a_second_run_finds_only_what_is_kept()
    {
        var (member, neighbour, other) = (await MemberAsync(), await MemberAsync(), await MemberAsync());
        await EverythingAsync(member, other);
        await EverythingAsync(neighbour, other);
        await Factory.DeletionDueAtAsync(member.Id, DateTimeOffset.UtcNow.AddMinutes(-1));
        await Factory.DrainOutboxAsync();

        var held = await HeldAsync(member.Id);
        held.Should().Match<Held>(row => row.Badges > 0 && row.Countries > 0 && row.History > 0 && row.Timeline > 0);
        var neighbours = (Rows: await HeldAsync(neighbour.Id), Download: await DownloadAsync(neighbour.Id));
        var others = await HeldAsync(other.Id);
        var footprint = await Factory.FootprintAsync(member.Id);

        var preview = await Factory.PreviewModuleAsync(Module, member.Id);

        preview.Select(result => (result.DataSet, result.Outcome, result.RecordsAffected)).Should().Equal(
            ("verifications about you", ErasureOutcome.Deleted, held.Checks - 2),
            (NeverGranted, ErasureOutcome.Deleted, 1),
            (Granted, ErasureOutcome.Retained, 1),
            ("your notes and details on verifications that stay", ErasureOutcome.Anonymized, 1),
            ("documents and selfies you sent to be verified", ErasureOutcome.Deleted, 5),
            ("trust profile", ErasureOutcome.Deleted, 1),
            ("badges", ErasureOutcome.Deleted, held.Badges),
            ("country standings", ErasureOutcome.Deleted, held.Countries),
            ("reputation", ErasureOutcome.Deleted, 1),
            ("reputation history", ErasureOutcome.Deleted, held.History),
            ("trust timeline", ErasureOutcome.Deleted, held.Timeline),
            ("strikes", ErasureOutcome.Retained, 1),
            ("moderation of your content", ErasureOutcome.Retained, 1),
            ("appeals", ErasureOutcome.Retained, 2),
            ("files you attached to appeals", ErasureOutcome.Deleted, 1),
            ("reports you filed", ErasureOutcome.Retained, 1),
            ("confirmations you gave", ErasureOutcome.Retained, 1),
            ("notes on confirmations you gave", ErasureOutcome.Anonymized, 1),
            ("confirmations of what you wrote", ErasureOutcome.Deleted, 1),
            ("your name on decisions you made as staff", ErasureOutcome.NothingHeld, 0),
            ("decisions you made as staff", ErasureOutcome.NothingHeld, 0),
            (RiskLine, ErasureOutcome.Retained, 0),
            (SafetyLine, ErasureOutcome.Retained, 0));

        preview.Should().OnlyContain(result => result.Outcome != ErasureOutcome.Retained
            || !string.IsNullOrWhiteSpace(result.Reason), "a retained set always says why");
        preview.Result("strikes").Reason.Should().Be(await ComplaintsReasonAsync());

        var receipt = await Factory.EraseModuleAsync(Module, member.Id);
        preview.ShouldMatchErasure(receipt);

        // Deleted means deleted, whatever a filter would hide. The rest is what the receipt said is kept: the
        // organisation's check, their appeals, a strike, the cases about what they published, what staff wrote for each
        // other, the confirmation they gave, and a signal that has not aged out.
        (await HeldAsync(member.Id)).Should().Be(new Held(
            Checks: 1, Documents: 0, Profiles: 0, Badges: 0, Countries: 0, Reputations: 0, History: 0, Timeline: 0,
            StaffNotes: 1, Appeals: 2, Strikes: 1, Signals: held.Signals, CasesAbout: 2, Reports: 0, Given: 1,
            Received: 0));

        // Nothing it announced wrote about them, and nobody else's records moved.
        await Factory.DrainOutboxAsync();
        (await Factory.FootprintAsync(member.Id)).Should().Be(footprint with
        {
            TrustProfiles = 0,
            ReputationProfiles = 0,
            ReputationEvents = 0,
            TrustTimeline = 1
        });
        (await HeldAsync(neighbour.Id)).Should().Be(neighbours.Rows);
        (await DownloadAsync(neighbour.Id)).Should().Be(neighbours.Download);
        (await HeldAsync(other.Id)).Should().Be(
            others with { Given = others.Given - 1 }, "what they confirmed of the member's went with it");

        ShouldHoldOnlyWhatWasKept(await Factory.EraseModuleAsync(Module, member.Id), receipt);
        (await Factory.PreviewAccountErasureAsync(member.Id)).ModulesWithoutErasureProvider.Should().NotContain(Module);
    }

    /// <summary>
    /// A line that appeared only for members somebody had reported, or whom a check had noticed, would tell them so. It
    /// is there for somebody who has never done anything at all, word for word.
    /// </summary>
    [Fact]
    public async Task Whether_anybody_reported_them_or_anything_looked_like_fraud_is_not_to_be_read_off_the_receipt()
    {
        var member = await MemberAsync();
        await EverythingAsync(member, await MemberAsync());

        var nobody = await Factory.PreviewModuleAsync(Module, Guid.NewGuid());
        var theirs = await Factory.PreviewModuleAsync(Module, member.Id);

        nobody.Where(result => result.Outcome != ErasureOutcome.NothingHeld).Select(result => result.DataSet)
            .Should().Equal(RiskLine, SafetyLine);
        theirs.Result(RiskLine).Should().Be(nobody.Result(RiskLine));
        theirs.Result(SafetyLine).Should().Be(nobody.Result(SafetyLine));
        theirs.Result(RiskLine).Reason.Should().Be(
            "Whether there are any is not shared, so that fraud checks keep working. Any there are age out, at most "
            + "30 days after they were recorded.");
        theirs.Result(SafetyLine).Reason.Should().Be(
            "Whether there are any is not shared, so that reporting stays safe. " + await ComplaintsReasonAsync());

        // The one case that is counted is the one they were told about.
        theirs.Outcome("moderation of your content").Should().Be((ErasureOutcome.Retained, 1));
        (await HeldAsync(member.Id)).CasesAbout.Should().Be(2);
    }

    // ── Documents and selfies ────────────────────────────────────────────────────────────────

    /// <summary>
    /// The whole account, as the platform erases it. Trust takes the files its checks name before Media looks at what
    /// is left, and Media then takes the ones that were uploaded for a check and never sent.
    /// </summary>
    [Fact]
    public async Task No_document_and_no_selfie_outlives_the_account_wherever_it_was_stored()
    {
        var member = await MemberAsync();
        var neighbour = await MemberAsync();

        var passport = await UploadAsync(member, "Passport.png", "verificationDocument");
        var selfie = await UploadAsync(member, "Selfie.png");
        var unsent = await UploadAsync(member, "Old passport.png", "verificationDocument");
        var bill = await StoreAsync("bill.png");

        // What their checks name and is not theirs to take: an upload of the neighbour's, and a bill that is in the
        // neighbour's check as well.
        var neighbours = await UploadAsync(neighbour, "Passport.png", "verificationDocument");
        var household = await StoreAsync("household-bill.png");

        await SubmitIdentityAsync(member, $"media:{passport}", $"media:{selfie}");
        await SeedAsync(
            Sent(member, bill), Sent(member, $"media:{neighbours}", selfie: household), Sent(neighbour, household));
        await Factory.DrainOutboxAsync();

        var gone = await LocationsAsync(passport, selfie, unsent);
        var kept = await LocationsAsync(neighbours);
        (await ExistAsync([.. gone, .. kept, Located(bill), Located(household)]))
            .Should().OnlyContain(exists => exists, "every file was stored");

        await Factory.DeletionDueAtAsync(member.Id, DateTimeOffset.UtcNow.AddMinutes(-1));
        AccountErasureReceipt receipt;

        using (var scope = Factory.Services.CreateScope())
        {
            // The platform's own, which this host keeps behind the one the rest of the suite deletes accounts with.
            receipt = await scope.ServiceProvider.GetRequiredService<AccountErasureService>().EraseAsync(member.Id);
            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        }

        receipt.Failures.Should().Equal(["Identity"], "everything else ran, and Identity needs a PostgreSQL sequence");
        receipt.Results.Where(result => result.Module == Module).ToList()
            .Outcome("documents and selfies you sent to be verified").Should().Be((ErasureOutcome.Deleted, 5));
        receipt.Results.Where(result => result.Module == "Media").ToList()
            .Outcome("identity documents and selfies").Should().Be((ErasureOutcome.Deleted, 1),
                "the one no check named, and none is said to be kept");

        (await ExistAsync([.. gone, Located(bill)])).Should().OnlyContain(exists => !exists);
        (await ExistAsync([.. kept, Located(household)])).Should().OnlyContain(exists => exists);

        var left = await RowsAsync<MediaAsset>(asset => asset.UploadedBy == UserId.From(member.Id));
        left.Should().BeEmpty("a row whose file is gone would lead nowhere");
        (await RowsAsync<MediaAsset>(asset => asset.UploadedBy == UserId.From(neighbour.Id))).Should().ContainSingle();
        (await HeldAsync(member.Id)).Documents.Should().Be(0);
        (await HeldAsync(neighbour.Id)).Documents.Should().Be(1);
    }

    /// <summary>
    /// A row that went before its file would leave a file nobody ever looks for again. A host with nothing to delete
    /// files with says so on the receipt, and the checks wait for one that has.
    /// </summary>
    [Fact]
    public async Task A_host_that_cannot_delete_files_says_so_and_leaves_the_checks_as_they_are()
    {
        var member = await MemberAsync();
        await SubmitIdentityAsync(member, $"media:{await UploadAsync(member, "Passport.png", "verificationDocument")}",
            $"media:{await UploadAsync(member, "Selfie.png")}");
        var before = await HeldAsync(member.Id);
        AccountErasureReceipt receipt;

        using (var scope = Factory.Services.CreateScope())
        {
            var services = scope.ServiceProvider;
            var trust = new TrustDataErasureProvider(
                services.GetRequiredService<DiasporaDbContext>(),
                [],
                services.GetRequiredService<IErasureRetention>(),
                services.GetRequiredService<IErasureContext>(),
                services.GetRequiredService<ModerationTargetRegistry>(),
                services.GetRequiredService<IClock>());

            receipt = await ActivatorUtilities
                .CreateInstance<AccountErasureService>(services, new List<IDataErasureProvider> { trust })
                .EraseAsync(member.Id);
            await services.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        }

        receipt.Failures.Should().Equal(Module);
        receipt.Results.Should().BeEmpty();
        var after = await HeldAsync(member.Id);
        (after.Checks, after.Documents).Should().Be((before.Checks, before.Documents));
        after.Checks.Should().BePositive();

        // The files are the last thing it does, so what never needed a file is gone already.
        (after.Profiles, after.Reputations, after.Timeline).Should().Be((0, 0, 0));

        // A run that can finish the job does.
        await EraseAsync(member);
        (await HeldAsync(member.Id)).Checks.Should().Be(0);
    }

    // ── What was checked for somebody else ───────────────────────────────────────────────────

    /// <summary>
    /// An organisation is checked because one of the people who run it asked. Whoever that was can leave: the badge is
    /// the organisation's, and so is losing it.
    /// </summary>
    [Fact]
    public async Task An_organisations_check_outlives_whoever_asked_for_it_and_still_ends_when_it_should()
    {
        var founder = await MemberAsync();
        var lapsing = await OrganisationAsync(founder);
        var withdrawn = await OrganisationAsync(founder);
        var administrator = await JoinAsync(founder, lapsing);
        await JoinAsync(founder, withdrawn, administrator);
        var certificate = await UploadAsync(administrator, "Certificate.png");

        var lapses = await AskAsync(administrator, lapsing, certificate);
        var ends = await AskAsync(administrator, withdrawn, await UploadAsync(administrator, "Statutes.png"));
        await DecideAsync(lapses, Approve);
        await DecideAsync(ends, Approve);
        var day = DateTimeOffset.UtcNow.AddDays(30);
        await ChangeAsync<VerificationRequest>(check => check.Id == VerificationRequestId.From(lapses),
            (check, entry) => entry.Property(nameof(VerificationRequest.ExpiresAt)).CurrentValue = day);
        var file = await LocationsAsync(certificate);
        var granted = await CheckAsync(lapses);
        await Factory.DeletionDueAtAsync(administrator.Id, DateTimeOffset.UtcNow.AddMinutes(-1));
        await Factory.DrainOutboxAsync();

        var receipt = await EraseAsync(administrator);

        receipt.Outcome(Granted).Should().Be((ErasureOutcome.Retained, 2));
        receipt.Result(Granted).Reason.Should().Be(
            "They belong to what was checked, which other people may still run or rely on. What you sent with them is "
            + "deleted.");
        (await ExistAsync(file)).Should().Equal(false);

        // The page says what it said, and nobody was told that anything had happened.
        (await Factory.UndeliveredAboutAsync(administrator.Id, lapses, ends)).Should().BeEmpty(
            "an erasure decides nothing about anybody's organisation");
        (await ReadAsync(SignedOut(), lapsing)).Should().Be(new Mark(true, "Verified", "Organization"));

        // On the row: what it is about, where it stands and since when. Nothing they sent.
        var row = await CheckAsync(lapses);
        row.Should().BeEquivalentTo(
            new
            {
                granted.UserId,
                granted.Type,
                granted.SubjectType,
                SubjectId = (Guid?)lapsing,
                granted.CorrelationId,
                granted.RequestedBy,
                Status = VerificationStatus.Approved,
                granted.SubmittedAt,
                granted.ReviewedAt,
                granted.ExpiresAt
            });
        row.HoldsWhatWasSent.Should().BeFalse();
        row.Documents.Should().BeEmpty();
        row.Reviews.Should().ContainSingle().Which.Notes.Should().BeNull();

        // On its day it is found and lapses, and staff can still take the other one back.
        var due = await Factory.ReadAsync(db =>
            new VerificationRequestRepository(db).ListExpiredGrantsAsync(day.AddMinutes(1), 500));
        due.Select(check => check.Id.Value).Should().Contain(lapses);
        await LapseAsync(lapses);
        await DecideAsync(ends, Withdraw);

        (await ReadAsync(founder, lapsing)).Should().Be(new Mark(false, "Expired", null));
        (await ReadAsync(founder, withdrawn)).Should().Be(new Mark(false, "Revoked", null));
        (await ReadAsync(SignedOut(), withdrawn)).VerificationState.Should().Be("Unverified");

        // Whoever asked is given nothing back by either.
        (await HeldAsync(administrator.Id)).Should().Be(new Held(Checks: 2));
        (await ReasonAsync(ends)).Should().Be("The register has struck it off.", "it is about the organisation now");
    }

    // ── What they said about other people's content ──────────────────────────────────────────

    /// <summary>
    /// One case keeps one report from each reporter, and the database holds it to that. Two of them can leave, and what
    /// they said still counts.
    /// </summary>
    [Fact]
    public async Task Two_people_who_reported_the_same_advert_can_both_leave()
    {
        var (first, second, third) = (await MemberAsync(), await MemberAsync(), await MemberAsync());
        var advert = await AdvertAsync(await MemberAsync());
        await ReportAsync(first, advert, "Asked me for 200 euros.");
        await ReportAsync(second, advert, "Wanted a deposit for the uniform.");

        foreach (var leaver in new[] { first, second })
        {
            var receipt = await EraseAsync(leaver);
            receipt.Outcome("reports you filed").Should().Be((ErasureOutcome.Retained, 1));
            receipt.Result("reports you filed").Reason.Should().Be(
                "Kept word for word, for whoever is responsible for what you reported. They no longer say that it was "
                + "you.");
        }

        await ReportAsync(third, advert, "The same again.");
        var item = await CaseAsync(advert);
        item.ReportCount.Should().Be(3);
        item.Reports.Select(report => report.Detail).Should().BeEquivalentTo(
            "Asked me for 200 euros.", "Wanted a deposit for the uniform.", "The same again.");
        item.Reports.Select(report => report.ReporterId.Value).Should().OnlyHaveUniqueItems()
            .And.Contain(third.Id).And.NotContain([first.Id, second.Id]);

        // Staff act on it. The one reporter who is still here is told, and each report is closed where it was filed.
        var before = (await Factory.FootprintAsync(first.Id), await Factory.FootprintAsync(third.Id));
        var staff = await StaffAsync();
        var desk = $"{Root}/moderation/queue/{item.Id.Value}";
        await SucceededAsync(await staff.Client.PostAsync($"{desk}/assign", content: null));
        await SucceededAsync(await staff.Client.PostAsJsonAsync(
            $"{desk}/decision",
            new { outcome = "HidePendingReview", reasonCode = "AsksForFees", note = "Charges before an interview." },
            JsonOptions));

        var decision = (await Factory.PendingOutboxAsync(limit: 1_000))
            .Where(message => message.EventType.Contains("ModerationActionTaken", StringComparison.Ordinal))
            .Select(message => JsonSerializer.Deserialize<ModerationActionTakenIntegrationEvent>(message.Payload)!)
            .Should().ContainSingle(action => action.ContentId == advert).Subject;
        decision.ReporterUserIds.Should().Equal(third.Id);
        decision.ModuleReportIds.Should().BeEquivalentTo(item.Reports.Select(report => report.ModuleReportId));

        await Factory.DrainOutboxAsync();
        (await Factory.FootprintAsync(first.Id)).Should().Be(before.Item1);
        (await Factory.FootprintAsync(third.Id)).Notifications.Should().BeGreaterThan(before.Item2.Notifications);
    }

    // ── Appeals ──────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task An_open_appeal_leaves_the_staff_queue_and_what_it_was_against_stands_as_it_did()
    {
        var member = await MemberAsync();
        var removed = Removed(member.Id);
        var struckOff = GrantedCheck(member.Id, about: "Organization");
        struckOff.Revoke(Moderator, "Nadia Karim", "Struck off.", DateTimeOffset.UtcNow);
        await SeedAsync(removed, struckOff);
        var deadline = (await RowAsync<ModerationItem>(row => row.Id == removed.Id)).AppealDeadline;
        var evidence = await UploadAsync(member, "Receipt.png");
        var file = await LocationsAsync(evidence);
        Guid[] filed =
        [
            await AppealAsync(member, "Content", removed.Id.Value, $"media:{evidence}"),
            await AppealAsync(member, "Verification", struckOff.Id.Value)
        ];
        await Factory.DrainOutboxAsync();
        var staff = await StaffAsync();
        (await QueueAsync(staff)).Should().Contain(filed);

        var receipt = await EraseAsync(member);

        receipt.Outcome("appeals").Should().Be((ErasureOutcome.Retained, 2));
        receipt.Result("appeals").Reason.Should().Be(
            "Any appeal still open is withdrawn. " + await ComplaintsReasonAsync());
        receipt.Outcome("files you attached to appeals").Should().Be((ErasureOutcome.Deleted, 1));

        (await QueueAsync(staff)).Should().NotContain(filed, "nobody is left to answer");
        (await ExistAsync(file)).Should().Equal(false);
        var appeals = await RowsAsync<Appeal>(appeal => appeal.UserId == UserId.From(member.Id));
        appeals.Should().HaveCount(2).And.OnlyContain(appeal =>
            appeal.Status == AppealStatus.Withdrawn && appeal.ResolvedAt != null && appeal.EvidenceKeys.Count == 0
            && appeal.Reason == "Please look at it again.");

        var item = await RowAsync<ModerationItem>(row => row.Id == removed.Id);
        item.Status.Should().Be(ModerationQueueStatus.Rejected);
        item.CurrentOutcome.Should().Be(ModerationOutcome.Remove);
        item.AppealDeadline.Should().NotBeNull().And.Be(deadline);
        (await CheckAsync(struckOff.Id.Value)).Status.Should().Be(VerificationStatus.Revoked);
    }

    // ── Late arrivals ────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// What was published just before an account was deleted arrives just after. Every one of these is sent about a
    /// member who is still here as well, so that nothing written means that nothing was written and not that nothing
    /// writes.
    /// </summary>
    [Fact]
    public async Task What_arrives_late_opens_no_check_no_profile_and_no_strike()
    {
        var gone = await MemberAsync();
        var here = await UnverifiedMemberAsync();
        var somebody = await MemberAsync();
        await Factory.DrainOutboxAsync();
        await EraseAsync(gone);
        (await HeldAsync(gone.Id)).Should().Be(new Held());
        (await HeldAsync(here)).Should().Be(new Held(), "a member who has confirmed nothing has given Trust nothing");
        var advert = (Gone: Guid.NewGuid(), Here: Guid.NewGuid());

        await Factory.PublishFactsAsync(
            [.. LateFacts(gone.Id, somebody.Id, advert.Gone), .. LateFacts(here, somebody.Id, advert.Here)]);
        await Factory.DrainOutboxAsync();

        // A removal of something they published stands, and closes, whoever is left to pay for it.
        var cases = new[] { Removed(gone.Id), Removed(here) };
        await SeedAsync([.. cases]);
        await ChangeAsync<ModerationItem>(item => item.Id == cases[0].Id || item.Id == cases[1].Id,
            (_, entry) => entry.Property(nameof(ModerationItem.AppealDeadline)).CurrentValue =
                DateTimeOffset.UtcNow.AddMinutes(-1));
        await Factory.Services.GetRequiredService<TrustConsequenceSweep>().RunOnceAsync(CancellationToken.None);
        await Factory.DrainOutboxAsync();

        // And somebody confirms, by name, what each of them wrote.
        (await ConfirmAsync(somebody, gone.Id)).Should().Be(HttpStatusCode.NotFound);
        (await ConfirmAsync(somebody, here)).Should().Be(HttpStatusCode.Created);

        (await HeldAsync(gone.Id)).Should().Be(new Held(CasesAbout: 1), "the case is about what they published");
        (await HeldAsync(here)).Should().Match<Held>(held =>
            held.Checks == 2 && held.Profiles == 1 && held.Badges > 0 && held.Reputations == 1 && held.History > 0
            && held.Timeline > 0 && held.Strikes == 1 && held.Signals > 0 && held.Given == 1 && held.Received == 2
            && held.Reports == 1);
        foreach (var item in cases)
        {
            (await RowAsync<ModerationItem>(row => row.Id == item.Id)).ConsequencesDue(DateTimeOffset.UtcNow)
                .Should().BeFalse("it is done with");
        }

        // What they had reported still counts, and does not say that it was them.
        var report = (await CaseAsync(advert.Gone)).Reports.Should().ContainSingle().Subject;
        report.Detail.Should().Be("Asked for a fee.");
        report.ReporterIsForgotten.Should().BeTrue();
        (await Factory.UndeliveredAboutAsync(gone.Id, here)).Should().BeEmpty("none of it was refused");
    }

    // ── A finding against them ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_suspended_members_profile_stays_with_the_finding_and_nothing_else()
    {
        var member = await MemberAsync();
        await Factory.DrainOutboxAsync();
        await ChangeAsync<TrustProfile>(profile => profile.UserId == UserId.From(member.Id), (profile, _) =>
        {
            profile.RecordGrant(VerificationType.Country, "GB", DateTimeOffset.UtcNow);
            profile.Suspend("Three strikes in a year.", DateTimeOffset.UtcNow);
        });

        var receipt = await EraseAsync(member);

        receipt.Outcome("trust profile").Should().Be((ErasureOutcome.Retained, 1));
        receipt.Result("trust profile").Reason.Should().Be(
            "Only the finding against your account stays. " + await ComplaintsReasonAsync());
        var kept = await ProfileAsync(member.Id);
        kept.Health.Should().Be(AccountHealth.Suspended);
        kept.HealthReasons.Should().Be("Three strikes in a year.");
        kept.Badges.Should().BeEmpty();
        kept.Countries.Should().BeEmpty();
        kept.Grants.Should().BeEmpty();
        kept.Tier.Should().Be(TrustTier.Untrusted);
        (await HeldAsync(member.Id)).Should().Be(new Held(Profiles: 1));

        // A late event finds it and leaves it alone.
        await Factory.PublishFactsAsync(LateFacts(member.Id, (await MemberAsync()).Id, Guid.NewGuid()));
        await Factory.DrainOutboxAsync();
        (await HeldAsync(member.Id)).Should().Be(new Held(Profiles: 1));
        (await ProfileAsync(member.Id)).ModifiedAt.Should().Be(kept.ModifiedAt);
    }

    // ── When the time is up ──────────────────────────────────────────────────────────────────

    /// <summary>
    /// Twelve months later nobody can complain any more, about them or about us. What was kept for that goes, all of
    /// it: also what they were never told about, because their receipt said of that that there may be some.
    /// </summary>
    [Fact]
    public async Task When_the_time_for_complaints_is_over_every_safety_record_goes_and_nobody_elses()
    {
        var (member, neighbour, other) = (await MemberAsync(), await MemberAsync(), await MemberAsync());
        await EverythingAsync(member, other);
        await EverythingAsync(neighbour, other);
        await ChangeAsync<TrustProfile>(profile => profile.UserId == UserId.From(member.Id), (profile, _) =>
            profile.Suspend("Three strikes in a year.", DateTimeOffset.UtcNow));
        await Factory.DrainOutboxAsync();
        var signals = (await HeldAsync(member.Id)).Signals;
        await EraseAsync(member);
        var kept = new Held(
            Checks: 1, Profiles: 1, StaffNotes: 1, Appeals: 2, Strikes: 1, Signals: signals, CasesAbout: 2, Given: 1);
        (await HeldAsync(member.Id)).Should().Be(kept);
        var decisions = await DecisionsAboutAsync(member.Id);
        decisions.Should().BePositive("something of theirs was removed");
        var neighbours = (
            Rows: await HeldAsync(neighbour.Id), Decisions: await DecisionsAboutAsync(neighbour.Id),
            Download: await DownloadAsync(neighbour.Id));
        var others = await HeldAsync(other.Id);

        // Gone through again while the time still runs, for something in another module: nothing here moves.
        (await Factory.EraseModuleAgainAsync(Module, member.Id)).Result("strikes").Until
            .Should().Be(ErasureRetentionEnd.ComplaintsPeriodEnds);
        (await HeldAsync(member.Id)).Should().Be(kept);

        var receipt = await Factory.EraseModuleAgainAsync(Module, member.Id, complaintsPeriodOver: true);

        receipt.Outcome("trust profile").Should().Be((ErasureOutcome.Deleted, 1));
        receipt.Outcome("strikes").Should().Be((ErasureOutcome.Deleted, 1));
        receipt.Outcome("moderation of your content").Should().Be((ErasureOutcome.Deleted, 2),
            "the one they were told about, and the one about something that is gone and that nobody can decide now");
        receipt.Outcome("appeals").Should().Be((ErasureOutcome.Deleted, 2));
        receipt.Outcome(SafetyLine).Should().Be((ErasureOutcome.Deleted, 1), "what staff had written for each other");
        receipt.Should().OnlyContain(result => result.Until == null, "nothing here waits for anything any more");

        (await HeldAsync(member.Id)).Should().Be(new Held(Checks: 1, Signals: signals, Given: 1),
            "the organisation's check, a signal that ages out by itself, and what they confirmed of somebody else's");
        (await DecisionsAboutAsync(member.Id)).Should().Be(0, "a decision goes with its case");

        (await HeldAsync(neighbour.Id)).Should().Be(neighbours.Rows);
        (await DecisionsAboutAsync(neighbour.Id)).Should().Be(neighbours.Decisions);
        (await DownloadAsync(neighbour.Id)).Should().Be(neighbours.Download);
        (await HeldAsync(other.Id)).Should().Be(others with { Reports = others.Reports - 1 },
            "what they had said in the case about it went with the case");

        (await Factory.EraseModuleAgainAsync(Module, member.Id, complaintsPeriodOver: true))
            .Should().NotContain(result => result.Outcome == ErasureOutcome.Deleted, "it was all done the first time");
    }

    /// <summary>
    /// A date cannot close what staff still have in front of them. It stays for as long as that takes, with what was
    /// reported in it, and the account is come back to until then.
    /// </summary>
    [Fact]
    public async Task A_case_nobody_has_decided_outlives_the_twelve_months_and_goes_once_somebody_has()
    {
        var (member, reporter) = (await MemberAsync(), await MemberAsync());
        var advert = await AdvertAsync(member);
        await ReportAsync(reporter, advert, "Asked me for 200 euros.");
        await EraseAsync(member);

        var waiting = await Factory.EraseModuleAgainAsync(Module, member.Id, complaintsPeriodOver: true);

        waiting.Should().ContainSingle(result => result.Until == ErasureRetentionEnd.ReviewEnds)
            .Which.RecordsAffected.Should().Be(1);
        var item = await CaseAsync(advert);
        item.Reports.Should().ContainSingle().Which.Detail.Should().Be("Asked me for 200 euros.");

        await Factory.EndReviewAsync(item.Id.Value);
        var receipt = await Factory.EraseModuleAgainAsync(Module, member.Id, complaintsPeriodOver: true);

        receipt.Outcome("moderation of your content").Should().Be((ErasureOutcome.Deleted, 1));
        receipt.Should().OnlyContain(result => result.Until == null);
        (await HeldAsync(member.Id)).CasesAbout.Should().Be(0);
    }

    /// <summary>
    /// One report that is not about money does not reach staff. There is a case, and it is in nobody's queue, so nobody
    /// is ever going to decide it. Whatever waited for that would wait for ever.
    /// </summary>
    [Fact]
    public async Task A_report_that_staff_never_see_keeps_nothing_waiting()
    {
        var (member, reporter) = (await MemberAsync(), await MemberAsync());
        var advert = await AdvertAsync(member);
        await ReportAsync(reporter, advert, "The hours are not what it says.", "Misleading");
        (await CaseAsync(advert)).IsListed.Should().BeFalse("it takes a second one");

        (await StillOpenAsync(advert)).Should().BeEmpty();
        await ReportAsync(await MemberAsync(), advert, "Not what it says at all.", "Misleading");
        (await StillOpenAsync(advert)).Should().Equal([advert], "now it is in front of staff");

        var quiet = await AdvertAsync(member);
        await ReportAsync(reporter, quiet, "The hours are not what it says.", "Misleading");
        await EraseAsync(member);
        var receipt = await Factory.EraseModuleAgainAsync(Module, member.Id, complaintsPeriodOver: true);

        receipt.Outcome("moderation of your content").Should().Be((ErasureOutcome.Deleted, 1));
        receipt.Should().ContainSingle(result => result.Until == ErasureRetentionEnd.ReviewEnds)
            .Which.RecordsAffected.Should().Be(1, "only the one that somebody still has to decide");
        (await CaseAsync(advert)).Reports.Should().HaveCount(2);
    }

    // ── The other side of the desk ───────────────────────────────────────────────────────────

    /// <summary>
    /// A decision somebody made as staff is part of the record it was made on. It keeps their identifier, which points
    /// at an account that names nobody, and loses the name that was written beside it.
    /// </summary>
    [Fact]
    public async Task What_they_decided_as_staff_stays_without_their_name()
    {
        var staff = await StaffAsync();
        var member = await MemberAsync();
        var (id, now) = (UserId.From(staff.Id), DateTimeOffset.UtcNow);
        var named = VerificationRequest.Open(UserId.From(member.Id), VerificationType.Professional, now);
        named.Queue(now);
        named.Approve(id, "Amara Okafor", "On the register of nurses.", now);
        await SeedAsync(named, Removed(member.Id, by: id));
        var unnamed = await SubmitIdentityAsync(
            member, await member.Client.UploadDocumentAsync(), await member.Client.UploadDocumentAsync());
        await SucceededAsync(await staff.Client.PostAsJsonAsync(
            $"{Root}/verifications/{unnamed}/review", Approve, JsonOptions));
        await Factory.DrainOutboxAsync();
        var download = await DownloadAsync(member.Id);

        var receipt = await EraseAsync(staff);

        receipt.Outcome("your name on decisions you made as staff").Should().Be((ErasureOutcome.Anonymized, 1),
            "a decision made over the API is stored without a name");
        receipt.Outcome("decisions you made as staff").Should().Be((ErasureOutcome.Retained, 3),
            "two approvals and a removal");
        receipt.Result("decisions you made as staff").Reason.Should().Be(
            "Decisions made as staff belong to the record of what they are about, and stay with it.");
        var decision = (await CheckAsync(named.Id.Value)).Reviews.Should().ContainSingle().Subject;
        decision.DecidedByName.Should().Be(Nobody);
        decision.ReviewerId.Should().Be(id);
        decision.Notes.Should().Be("On the register of nurses.");
        var other = (await CheckAsync(unnamed)).Reviews.Should().ContainSingle().Subject;
        other.DecidedByName.Should().BeNull();
        other.ReviewerId.Should().Be(id);
        (await DownloadAsync(member.Id)).Should().Be(download);
    }

    // ── The download ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task The_download_gives_back_every_record_and_nobody_elses()
    {
        var member = await MemberAsync();
        var other = await MemberAsync();
        var world = await EverythingAsync(member, other);
        await Factory.DrainOutboxAsync();
        var held = await HeldAsync(member.Id);

        var sections = await Factory.ExportModuleAsync(Module, member.Id);

        sections.Where(section => section.WithheldReason is null)
            .Select(section => (section.DataSet, section.Records.Count)).Should().Equal(
                ("trust profile", 1),
                ("badges", held.Badges),
                ("country standings", held.Countries),
                ("reputation", 1),
                ("reputation history", held.History),
                ("trust timeline", held.Timeline),
                ("verifications", held.Checks),
                ("strikes", 1),
                ("moderation of your content", 1),
                ("appeals", 2),
                ("reports you filed", 1),
                ("confirmations you gave", 1),
                ("confirmations of what you wrote", 1));

        var checks = sections.Records("verifications");
        var identity = checks.Single(record => Equals(record["verificationId"], world.Identity));
        identity["status"].Should().Be("Approved");
        identity["name"].Should().Be(OwnName, "it was sent under that one");
        identity["selfie"].Should().BeEquivalentTo(new Dictionary<string, object?> { ["mediaId"] = world.Selfie });
        Children(identity, "documents").Should().ContainSingle().Which.Should().Contain(
            KeyValuePair.Create("mediaId", (object?)world.Passport),
            KeyValuePair.Create("number", (object?)"A12345678"),
            KeyValuePair.Create("issuingCountry", (object?)"GH"));
        Children(identity, "decisions").Should().ContainSingle().Which["by"].Should().Be("Compliance team");
        var country = checks.Single(record => Equals(record["type"], "Country"));
        country["targetCountry"].Should().Be("GB");
        country["arrivedOn"].Should().Be(new DateOnly(2019, 3, 1));
        country["expertise"].Should().BeEquivalentTo(new[] { "Housing" });
        var organisation = checks.Single(record => Equals(record["about"], "Organization"));
        organisation["aboutId"].Should().Be(world.Organisation);

        sections.Records("reports you filed").Should().ContainSingle()
            .Which["comment"].Should().Be("Asked me for a fee.");
        sections.Records("confirmations you gave").Should().ContainSingle()
            .Which["note"].Should().Be("I was there too.");
        var removed = sections.Records("moderation of your content").Should().ContainSingle().Subject;
        removed["title"].Should().Be("Care Assistant");
        removed["outcome"].Should().Be("Remove");
        removed["note"].Should().Be("It asks for money before an interview.");
        sections.Records("appeals").Select(record => record["reason"]).Should().BeEquivalentTo(
            ["The fee is refunded.", "The first photo was blurred."]);

        // Nobody else is in it, on either side of the desk, and nothing says who reported them, what looked like fraud,
        // what a check noticed, or where a file is stored.
        sections.AllValues().Should().NotContain(value =>
            value.Contains(other.Id.ToString(), StringComparison.OrdinalIgnoreCase)
            || value.Contains(Moderator.Value.ToString(), StringComparison.OrdinalIgnoreCase)
            || value.Contains(SecondModerator.Value.ToString(), StringComparison.OrdinalIgnoreCase)
            || value.Contains("Nadia Karim", StringComparison.Ordinal)
            || value.Contains("Said by the reporter", StringComparison.Ordinal)
            || value.Contains("Only for staff", StringComparison.Ordinal)
            || value.Contains("possible-scam", StringComparison.Ordinal)
            || value.Contains("media:", StringComparison.Ordinal)
            || value.Contains(world.Bill, StringComparison.Ordinal));
        sections.AllKeys().Should().NotContain(key =>
            key.Contains("risk", StringComparison.OrdinalIgnoreCase)
            || key.Contains("storage", StringComparison.OrdinalIgnoreCase)
            || key.Contains("flag", StringComparison.OrdinalIgnoreCase)
            || key.Contains("reviewer", StringComparison.OrdinalIgnoreCase)
            || key.Contains("reporter", StringComparison.OrdinalIgnoreCase)
            || key.Contains("staff", StringComparison.OrdinalIgnoreCase));

        // What is withheld is said, and said to everybody.
        string[] withheld =
        [
            "fraud-risk signals and score", "moderators' private notes", "automatic moderation flags",
            "reports about what you published"
        ];
        sections.Where(section => section.WithheldReason is not null).Select(section => section.DataSet)
            .Should().Equal(withheld);
        var nobody = await Factory.ExportModuleAsync(Module, Guid.NewGuid());
        nobody.Where(section => section.WithheldReason is not null)
            .Select(section => (section.DataSet, section.WithheldReason)).Should().Equal(
                sections.Where(section => section.WithheldReason is not null)
                    .Select(section => (section.DataSet, section.WithheldReason)));
        nobody.Where(section => section.WithheldReason is null)
            .Should().OnlyContain(section => section.Records.Count == 0);
        (await Factory.ExportAccountAsync(member.Id)).ModulesWithoutExportProvider.Should().NotContain(Module);
    }

    /// <summary>
    /// Nobody loses a word they were not given first. What an erasure deletes, empties or writes over is read from the
    /// rows themselves, so a field that goes one day and is left out of the download is found here.
    /// </summary>
    [Fact]
    public async Task Whatever_goes_was_in_the_download_or_is_on_the_list_of_what_is_not()
    {
        var member = await MemberAsync();
        await EverythingAsync(member, await MemberAsync());
        var now = DateTimeOffset.UtcNow;
        var everything = GrantedCheck(member.Id, about: "Business");
        everything.WithSelfie("media:0c8e5c5e-3f0a-4f0b-9a53-2f4b6f0d7a11");
        everything.Revoke(Moderator, "Nadia Karim", "The company was dissolved.", now);

        // About them, so it goes with the name of whoever refused it. And points for a report of theirs that was
        // upheld, which came from another module.
        var refused = VerificationRequest.Open(UserId.From(member.Id), VerificationType.Professional, now);
        refused.Queue(now);
        refused.Reject(
            Moderator, "Nadia Karim", VerificationRejectionReason.INVALID_DOCUMENT, "It could not be read.", now);
        await SeedAsync(everything, refused);
        await Factory.PublishFactsAsync(new ContentReportUpheldIntegrationEvent
        {
            ReportId = Guid.NewGuid(),
            Module = "jobs",
            ContentType = ModerationContentTypes.Job,
            ContentId = Guid.NewGuid(),
            ReporterUserId = member.Id,
            ContentOwnerUserId = Guid.NewGuid(),
            UpheldAt = now
        });
        await Factory.DrainOutboxAsync();

        // A badge that a rule gave, which names the rule. Nobody who joins after 2026 gets this one.
        await Factory.ChangeAsync(async db => (await db.Set<TrustProfile>().Include(row => row.Badges)
            .SingleAsync(row => row.UserId == UserId.From(member.Id)))
            .AwardBadge(BadgeType.EarlyMember, null, nameof(EarlyMemberBadgeRule), now));

        var download = (await Factory.ExportModuleAsync(Module, member.Id)).AllValues();
        var before = await WordsAsync(member.Id);
        await EraseAsync(member);
        var after = await WordsAsync(member.Id);

        var gone = before
            .Where(word => word.Value.Length > 0 && after.GetValueOrDefault(word.Key) != word.Value)
            .ToList();

        // A reference to an upload is given as the upload it names.
        gone.Where(word => !download.Contains(word.Value) && !download.Contains(word.Value.Split(':')[^1]))
            .Select(word => word.Key.Field).Distinct().Should().BeEquivalentTo(
            [
                // How the platform finds things again.
                "VerificationRequest.CorrelationId", "VerificationRequest.RequestedBy",
                "VerificationDocument.StorageKey", "ReputationEvent.AwardKey", "ReputationEvent.SourceId",
                "TrustEvent.Icon",

                // Who decided, and what they wrote to each other. The download says that it leaves this out.
                "VerificationReview.DecidedByName", "VerificationReview.Notes", "VerificationDocument.ReviewComment",
                "BadgeAward.AwardedBy"
            ]);
        gone.Select(word => word.Key.Field).Should().Contain(
            [
                "VerificationRequest.SupportingNotes", "VerificationRequest.SubmissionMetadata",
                "VerificationRequest.SubjectName", "VerificationRequest.Nationality",
                "VerificationRequest.ResidenceCountry", "VerificationRequest.TargetCountry",
                "VerificationRequest.ArrivalDate", "VerificationRequest._expertiseAreas",
                "VerificationRequest.SelfieStorageKey",
                "VerificationRequest.RejectionDetails", "VerificationDocument.DocumentNumber",
                "Appeal._evidenceKeys", "CommunityContribution.Note"
            ],
            "otherwise this looked at nothing");
    }

    // ── Running it ───────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The module's erasure as the platform runs it once the thirty days are over: it does what it said it would, and
    /// asked again it finds only what it kept.
    /// </summary>
    private async Task<IReadOnlyList<ErasureResult>> EraseAsync(Person member)
    {
        await Factory.DeletionDueAtAsync(member.Id, DateTimeOffset.UtcNow.AddMinutes(-1));

        var preview = await Factory.PreviewModuleAsync(Module, member.Id);
        var receipt = await Factory.EraseModuleAsync(Module, member.Id);

        preview.ShouldMatchErasure(receipt);
        ShouldHoldOnlyWhatWasKept(await Factory.EraseModuleAsync(Module, member.Id), receipt);

        return receipt;
    }

    /// <summary>
    /// A later run reports what is kept as it did before, and nothing else. What they reported is kept and no longer
    /// found by their name, so the first run is the only one that can count it.
    /// </summary>
    private static void ShouldHoldOnlyWhatWasKept(
        IReadOnlyList<ErasureResult> again, IReadOnlyList<ErasureResult> first) =>
        again.Select(result => (result.DataSet, result.Outcome, result.RecordsAffected)).Should().Equal(
            first.Select(result => result.Outcome == ErasureOutcome.Retained && result.DataSet != "reports you filed"
                ? (result.DataSet, result.Outcome, result.RecordsAffected)
                : (result.DataSet, ErasureOutcome.NothingHeld, 0)));

    private async Task<string> DownloadAsync(Guid member) =>
        JsonSerializer.Serialize(await Factory.ExportModuleAsync(Module, member), JsonOptions);

    private async Task<string> ComplaintsReasonAsync()
    {
        using var scope = Factory.Services.CreateScope();

        return await Task.FromResult(scope.ServiceProvider.GetRequiredService<IErasureRetention>().ComplaintsReason);
    }

    /// <summary>
    /// What was published about a member while they were still here: they confirmed a phone and an address, a document
    /// of theirs was refused as altered, something they wrote was confirmed and something they confirmed was not
    /// theirs, and they reported an advert.
    /// </summary>
    private static IIntegrationEvent[] LateFacts(Guid member, Guid somebody, Guid advert) =>
    [
        new UserPhoneVerifiedIntegrationEvent
        {
            UserId = member,
            PhoneNumber = "+447700900123",
            VerifiedAt = DateTimeOffset.UtcNow
        },
        new UserEmailVerifiedIntegrationEvent
        {
            UserId = member,
            EmailAddress = "amara@example.com",
            VerifiedAt = DateTimeOffset.UtcNow
        },
        new VerificationRejectedIntegrationEvent
        {
            VerificationId = Guid.NewGuid(),
            UserId = member,
            VerificationType = "Identity",
            ReasonCode = nameof(VerificationRejectionReason.SUSPECTED_FRAUD),
            RejectedAt = DateTimeOffset.UtcNow
        },
        new ContentReportUpheldIntegrationEvent
        {
            ReportId = Guid.NewGuid(),
            Module = "jobs",
            ContentType = ModerationContentTypes.Job,
            ContentId = Guid.NewGuid(),
            ReporterUserId = member,
            ContentOwnerUserId = somebody,
            UpheldAt = DateTimeOffset.UtcNow
        },
        Corroboration(author: member, by: somebody),
        Corroboration(author: somebody, by: member),
        new ContentReportFiledIntegrationEvent
        {
            Module = "jobs",
            ContentType = ModerationContentTypes.Job,
            ContentId = advert,
            ContentOwnerUserId = somebody,
            ReporterUserId = member,
            ReasonCode = nameof(ModerationReasonCode.AsksForFees),
            ModuleReason = "FeeRequested",
            Detail = "Asked for a fee.",
            ModuleReportId = Guid.NewGuid(),
            ContentTitle = "Care Assistant",
            FiledAt = DateTimeOffset.UtcNow
        }
    ];

    private static CommunityReactionAddedIntegrationEvent Corroboration(Guid author, Guid by) => new()
    {
        ContentType = "post",
        ContentId = Guid.NewGuid(),
        UserId = by,
        ReactionKey = "confirmed",
        Sentiment = "corroborating",
        ContentAuthorId = author,
        CountryCode = "GB"
    };

    // ── People and what is held about them ───────────────────────────────────────────────────

    private sealed record World(Guid Identity, Guid Passport, Guid Selfie, string Bill, Guid Organisation);

    /// <summary>
    /// One of everything the module can hold about a member, with somebody else at the other end of whatever has two.
    /// What a person does goes over HTTP; what only time or a second member of staff brings about is written straight
    /// in.
    /// </summary>
    private async Task<World> EverythingAsync(Person member, Person other)
    {
        var now = DateTimeOffset.UtcNow;
        var (id, others) = (UserId.From(member.Id), UserId.From(other.Id));

        // Checked and approved, which is where a level, a badge, a country, points and a timeline come from.
        var passport = await UploadAsync(member, "Passport.png", "verificationDocument");
        var selfie = await UploadAsync(member, "Selfie.png");
        var identity = await SubmitIdentityAsync(member, $"media:{passport}", $"media:{selfie}");
        await DecideAsync(identity, Approve);
        var bill = await StoreAsync("bill.png");
        var country = Sent(member, bill);
        await SeedAsync(country);
        await DecideAsync(country.Id.Value, Approve);

        // For an organisation others can join, granted; and for a business, still waiting.
        var organisation = await OrganisationAsync(member);
        await DecideAsync(await AskAsync(member, organisation, await UploadAsync(member, "Statutes.png")), Approve);
        var business = VerificationRequest.Open(id, VerificationType.Business, now).WithSubject(
            "Business", Guid.NewGuid(), requestedBy: "Marketplace", metadata: "displayName=Mensah Fabrics");
        business.AttachMediaEvidence(Guid.NewGuid(), VerificationDocumentType.BusinessRegistration, now);
        business.Queue(now);

        // Something they published was removed, and they have asked for it back. Something else was reported and nobody
        // has decided. Somebody else's was reported by them.
        var removed = Removed(member.Id);
        removed.RecordAiReview(clean: false, 0.9m, ["possible-scam"], now);
        removed.MarkAppealed(now);
        var undecided = Reported(member.Id, by: others, "Said by the reporter.");
        var reported = Reported(other.Id, by: id, "Asked me for a fee.");
        var open = Appeal.File(id, AppealType.Content, removed.Id.Value.ToString(), "The fee is refunded.", now);
        open.AttachEvidence($"media:{Guid.NewGuid()}");
        var answered = Appeal.File(
            id, AppealType.Verification, Guid.NewGuid().ToString(), "The first photo was blurred.", now.AddDays(-40));
        answered.Decide(Moderator, upheld: false, "It could still not be read.", now.AddDays(-38));

        await SeedAsync(
            business, removed, undecided, reported, open, answered,
            Strike.Issue(id, removed.Id, ModerationAreas.Jobs, activeStrikes: 1, now),
            RiskSignal.VerificationRejected(id, Guid.NewGuid(), VerificationType.Identity, now),
            TrustEvent.Record(id, "note", "Only for staff", now, memberVisible: false),
            Confirmed(author: others, by: id, "I was there too."),
            Confirmed(author: id, by: others, "True."));

        return new World(identity, passport, selfie, bill, organisation);
    }

    /// <summary>A member who registered and never confirmed a phone, so nothing has been checked about them.</summary>
    private async Task<Guid> UnverifiedMemberAsync()
    {
        var phone = await RegisterAsync();

        using var scope = Factory.Services.CreateScope();

        return (await scope.ServiceProvider.GetRequiredService<IUserRepository>()
            .GetByPhoneNumberAsync(PhoneNumber.Create(phone)))!.Id.Value;
    }

    /// <summary>How many rows of each kind name a member. Read from the tables, whatever a filter would hide.</summary>
    private sealed record Held(
        int Checks = 0,
        int Documents = 0,
        int Profiles = 0,
        int Badges = 0,
        int Countries = 0,
        int Reputations = 0,
        int History = 0,
        int Timeline = 0,
        int StaffNotes = 0,
        int Appeals = 0,
        int Strikes = 0,
        int Signals = 0,
        int CasesAbout = 0,
        int Reports = 0,
        int Given = 0,
        int Received = 0);

    private Task<Held> HeldAsync(Guid member) =>
        Factory.ReadAsync(async db =>
        {
            var id = UserId.From(member);
            var checks = await db.Set<VerificationRequest>().IgnoreQueryFilters().AsNoTracking()
                .Include(row => row.Documents).Where(row => row.UserId == id).ToListAsync();
            var profiles = await db.Set<TrustProfile>().IgnoreQueryFilters().AsNoTracking()
                .Include(row => row.Badges).Include(row => row.Countries).Where(row => row.UserId == id).ToListAsync();
            var reputations = await db.Set<ReputationProfile>().IgnoreQueryFilters().AsNoTracking()
                .Include(row => row.Events).Where(row => row.UserId == id).ToListAsync();

            return new Held(
                checks.Count,
                checks.Sum(row => row.Documents.Count + (row.SelfieStorageKey is null ? 0 : 1)),
                profiles.Count,
                profiles.Sum(row => row.Badges.Count),
                profiles.Sum(row => row.Countries.Count),
                reputations.Count,
                reputations.Sum(row => row.Events.Count),
                await CountAsync<TrustEvent>(db, row => row.UserId == id && row.IsMemberVisible),
                await CountAsync<TrustEvent>(db, row => row.UserId == id && !row.IsMemberVisible),
                await CountAsync<Appeal>(db, row => row.UserId == id),
                await CountAsync<Strike>(db, row => row.MemberId == id),
                await CountAsync<RiskSignal>(db, row => row.UserId == id),
                await CountAsync<ModerationItem>(db, row => row.AuthorId == id),
                await CountAsync<ModerationCaseReport>(db, row => row.ReporterId == id),
                await CountAsync<CommunityContribution>(db, row => row.ConfirmedByUserId == id),
                await CountAsync<CommunityContribution>(db, row => row.AuthorUserId == id));
        });

    /// <summary>The decisions in every case about what a member published.</summary>
    private Task<int> DecisionsAboutAsync(Guid member) =>
        Factory.ReadAsync(db => db.Set<ModerationItem>().Where(item => item.AuthorId == UserId.From(member))
            .SelectMany(item => item.Decisions)
            .CountAsync());

    private static Task<int> CountAsync<T>(DiasporaDbContext db, Expression<Func<T, bool>> which)
        where T : class =>
        db.Set<T>().IgnoreQueryFilters().CountAsync(which);

    /// <summary>
    /// Every text, every date without a time and every list on the rows about a member, by row and by field. Who last
    /// wrote to a row is not one of them.
    /// </summary>
    private Task<Dictionary<(string Field, string Row), string>> WordsAsync(Guid member) =>
        Factory.ReadAsync(async db =>
        {
            var id = UserId.From(member);
            await db.Set<VerificationRequest>().IgnoreQueryFilters().Include(row => row.Documents)
                .Include(row => row.Reviews).Where(row => row.UserId == id).LoadAsync();
            await db.Set<TrustProfile>().IgnoreQueryFilters().Include(row => row.Badges).Include(row => row.Countries)
                .Where(row => row.UserId == id).LoadAsync();
            await db.Set<ReputationProfile>().IgnoreQueryFilters().Include(row => row.Events)
                .Where(row => row.UserId == id).LoadAsync();
            await db.Set<TrustEvent>().IgnoreQueryFilters().Where(row => row.UserId == id).LoadAsync();
            await db.Set<Appeal>().IgnoreQueryFilters().Where(row => row.UserId == id).LoadAsync();
            await db.Set<Strike>().IgnoreQueryFilters().Where(row => row.MemberId == id).LoadAsync();
            await db.Set<CommunityContribution>().IgnoreQueryFilters()
                .Where(row => row.ConfirmedByUserId == id).LoadAsync();

            return db.ChangeTracker.Entries()
                .Where(row => !row.Metadata.IsOwned())
                .SelectMany(row => row.Properties
                    .Where(field => field.Metadata.Name is not ("CreatedBy" or "ModifiedBy"))
                    .SelectMany(field => Words(field.CurrentValue).Select((word, index) => (
                        Field: $"{row.Metadata.ClrType.Name}.{field.Metadata.Name}",
                        Row: $"{row.Property("Id").CurrentValue}#{index}",
                        Value: word))))
                .ToDictionary(word => (word.Field, word.Row), word => word.Value);
        });

    private static IEnumerable<string> Words(object? value) => value switch
    {
        null => [],
        string text => [text],
        Guid id => [id.ToString()],
        DateOnly date => [Convert.ToString(date, CultureInfo.InvariantCulture)!],
        IEnumerable list => list.Cast<object>().Select(item => item.ToString()!),
        _ => []
    };

    // ── What they do over HTTP ───────────────────────────────────────────────────────────────

    private sealed record Submitted(Guid VerificationId);

    private static async Task<Guid> SubmitIdentityAsync(Person member, string document, string selfie) =>
        (await IdentityApiClient.ReadDataAsync<Submitted>(await member.Client.PostAsJsonAsync(
            $"{Root}/verifications/identity",
            new
            {
                documentType = "Passport",
                issueCountry = "GH",
                documentNumber = "A12345678",
                documentReference = document,
                selfieReference = selfie
            },
            JsonOptions))).VerificationId;

    private static async Task<Guid> AppealAsync(Person member, string type, Guid target, params string[] files)
    {
        var filed = await member.Client.PostAsJsonAsync(
            $"{Root}/appeals",
            new
            {
                type,
                targetId = target.ToString(),
                reason = "Please look at it again.",
                additionalDocuments = files,
                correctionRequest = false
            },
            JsonOptions);
        filed.StatusCode.Should().Be(HttpStatusCode.Created, await filed.Content.ReadAsStringAsync());

        return (await DataAsync(filed)).GetProperty("appealId").GetGuid();
    }

    /// <summary>
    /// What waits for staff, of the two kinds these tests file. Every page of it: the suite shares one database.
    /// </summary>
    private static async Task<IReadOnlyList<Guid>> QueueAsync(Person staff)
    {
        var waiting = new List<Guid>();

        foreach (var type in new[] { "Content", "Verification" })
        {
            var page = 0;
            JsonElement queue;

            do
            {
                queue = await DataAsync(await staff.Client.GetAsync(
                    $"{Root}/appeals/queue?type={type}&pageSize=50&page={++page}"));
                waiting.AddRange(queue.GetProperty("items").EnumerateArray()
                    .Select(row => row.GetProperty("appealId").GetGuid()));
            }
            while (queue.GetProperty("hasNextPage").GetBoolean());
        }

        return waiting;
    }

    private static async Task<HttpStatusCode> ConfirmAsync(Person confirmer, Guid author) =>
        (await confirmer.Client.PostAsJsonAsync(
            $"{Root}/contributions/confirmations",
            new
            {
                targetType = "community-update",
                targetId = $"u-{Guid.NewGuid():N}",
                authorUserId = author,
                countryCode = "GB"
            },
            JsonOptions)).StatusCode;

    private static async Task<Guid> AdvertAsync(Person owner)
    {
        var employer = (await DataAsync(await owner.Client.PostAsJsonAsync(
            $"{Jobs}/employers",
            new
            {
                displayName = $"Harbour Care {Guid.NewGuid():N}",
                organizationType = "Healthcare",
                countryCode = "DE"
            },
            JsonOptions))).GetProperty("employerId").GetGuid();
        var advert = (await DataAsync(await owner.Client.PostAsJsonAsync(
            $"{Jobs}/",
            new
            {
                employerId = employer,
                title = "Care Assistant",
                description = "A posting created by the integration suite for reports whose authors leave.",
                categoryKey = "healthcare",
                jobType = "FullTime",
                experienceLevel = "Mid",
                countryCode = "DE",
                cityName = "Berlin",
                workplaceType = "OnSite"
            },
            JsonOptions))).GetProperty("jobId").GetGuid();
        await SucceededAsync(await owner.Client.PostAsJsonAsync(
            $"{Jobs}/{advert}/publish", new { openImmediately = true }, JsonOptions));

        return advert;
    }

    private async Task ReportAsync(Person reporter, Guid advert, string detail, string reason = "FeeRequested")
    {
        await SucceededAsync(await reporter.Client.PostAsJsonAsync(
            $"{Jobs}/postings/{advert}/reports", new { reason, detail }, JsonOptions));
        await Factory.DrainOutboxAsync();
    }

    /// <summary>What the modules are told when they ask whether staff still have to decide about a job.</summary>
    private async Task<IReadOnlySet<Guid>> StillOpenAsync(Guid advert)
    {
        using var scope = Factory.Services.CreateScope();

        return await scope.ServiceProvider.GetRequiredService<IModerationReviews>()
            .StillOpenAsync(ModerationContentTypes.Job, [advert]);
    }

    // ── An organisation ──────────────────────────────────────────────────────────────────────

    private sealed record Mark(bool IsVerified, string VerificationState, string? VerificationBadge);

    private static async Task<Guid> OrganisationAsync(Person founder)
    {
        var id = (await DataAsync(await founder.Client.PostAsJsonAsync(
            Organizations,
            new
            {
                name = $"Harbour Association {Guid.NewGuid():N}",
                summary = "A body seeded for the erasure tests.",
                organizationTypeKey = "cultural-association",
                countryCode = "GB",
                cityName = "London"
            },
            JsonOptions))).GetProperty("organizationId").GetGuid();
        await SucceededAsync(await founder.Client.PostAsJsonAsync(
            $"{Organizations}/{id}/publish", new { }, JsonOptions));

        return id;
    }

    /// <summary>Somebody invited to help run it, who accepts: a new member unless one is given.</summary>
    private async Task<Person> JoinAsync(Person founder, Guid organisation, Person? person = null)
    {
        person ??= await MemberAsync();
        var membership = (await DataAsync(await founder.Client.PostAsJsonAsync(
            $"{Organizations}/{organisation}/members/invitations",
            new { memberUserId = person.Id, role = "Administrator" },
            JsonOptions))).GetProperty("membershipId").GetGuid();
        await SucceededAsync(await person.Client.PostAsJsonAsync(
            $"{Organizations}/{organisation}/members/{membership}/decision", new { approve = true }, JsonOptions));

        return person;
    }

    /// <summary>Asks for the organisation to be checked, and returns Trust's case.</summary>
    private async Task<Guid> AskAsync(Person asker, Guid organisation, Guid evidence)
    {
        await SucceededAsync(await asker.Client.PostAsJsonAsync(
            $"{Organizations}/{organisation}/verification",
            new { evidenceMediaIds = new[] { evidence } },
            JsonOptions));

        return (await RowAsync<Organization>(row => row.Id == OrganizationId.From(organisation)))
            .TrustMark.VerificationId!.Value;
    }

    private static async Task<Mark> ReadAsync(Person reader, Guid organisation) =>
        await IdentityApiClient.ReadDataAsync<Mark>(await reader.Client.GetAsync($"{Organizations}/{organisation}"));

    // ── Files ────────────────────────────────────────────────────────────────────────────────

    private static async Task<Guid> UploadAsync(Person person, string fileName, string kind = "image")
    {
        using var form = new MultipartFormDataContent();
        using var file = new ByteArrayContent(OnePixelPng);
        file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(file, "file", fileName);
        form.Add(new StringContent(kind), "kind");

        return (await DataAsync(await person.Client.PostAsync("/api/v1/media/uploads/direct", form)))
            .GetProperty("mediaId").GetGuid();
    }

    /// <summary>A file written through the platform's storage service, which records nothing about it.</summary>
    private async Task<string> StoreAsync(string name)
    {
        var key = $"verification/{Guid.NewGuid():N}-files/{name}";

        using var scope = Factory.Services.CreateScope();
        using var bytes = new MemoryStream(OnePixelPng);
        await scope.ServiceProvider.GetRequiredService<IStorageService>().UploadAsync(bytes, key, "image/png");

        return key;
    }

    private StorageLocation Located(string key) =>
        StorageLocation.Create(
            Factory.Services.GetRequiredService<StorageProviderRegistry>().Default.Name,
            Factory.Services.GetRequiredService<IOptions<MediaStorageOptions>>().Value.Container,
            StorageKey.Create(key));

    private async Task<StorageLocation[]> LocationsAsync(params Guid[] uploads)
    {
        var ids = uploads.Select(MediaId.From).ToList();
        var assets = await RowsAsync<MediaAsset>(asset => ids.Contains(asset.Id));
        assets.Should().HaveCount(uploads.Length);

        return [.. assets.Select(asset => asset.Location)];
    }

    /// <summary>Whether each file is there, asked of the store and not of the row that names it.</summary>
    private async Task<IReadOnlyList<bool>> ExistAsync(params StorageLocation[] files)
    {
        var registry = Factory.Services.GetRequiredService<StorageProviderRegistry>();
        var there = new List<bool>();

        foreach (var file in files)
        {
            there.Add(await registry.Resolve(file.Provider).Value.ExistsAsync(file.Container, file.Key));
        }

        return there;
    }

    // ── Rows ─────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// A check that waits for a reviewer, with whatever its row holds where the files are named. What is sent today
    /// names the member's own uploads (23 Dec 2026). Older rows can hold a key in the store as well.
    /// </summary>
    private static VerificationRequest Sent(Person member, string document, string? selfie = null)
    {
        var now = DateTimeOffset.UtcNow;
        var check = VerificationRequest.Open(UserId.From(member.Id), VerificationType.Country, now)
            .WithResidencyClaim("GB", new DateOnly(2019, 3, 1), ["Housing"])
            .WithSelfie(selfie);
        check.AttachDocument(VerificationDocumentType.UtilityBill, document, now);
        check.Queue(now);

        return check;
    }

    /// <summary>A granted check about something other than the member, sent with everything there is to send.</summary>
    private static VerificationRequest GrantedCheck(Guid member, string about)
    {
        var at = DateTimeOffset.UtcNow.AddDays(-9);
        var check = VerificationRequest.Open(UserId.From(member), VerificationType.Business, at)
            .WithSubject(about, Guid.NewGuid(), requestedBy: "Marketplace", metadata: "displayName=Mensah Fabrics")
            .WithDiasporaClaim("GH", "FR")
            .WithNotes("I am the treasurer.")
            .WithResidencyClaim("BE", new DateOnly(2015, 6, 4), ["Tailoring"]);
        check.AttachMediaEvidence(Guid.NewGuid(), VerificationDocumentType.BusinessRegistration, at);
        check.Queue(at);
        check.Approve(Moderator, "Nadia Karim", "Only for staff: seen on the register.", at);

        return check;
    }

    private static CommunityContribution Confirmed(UserId author, UserId by, string note) =>
        CommunityContribution.Record(
            by, author, "community-update", $"u-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, "GB", note);

    private static ModerationItem Reported(Guid owner, UserId by, string detail)
    {
        var item = ModerationItem.OpenForReports(
            ModerationContentTypes.Job, ModerationAreas.Jobs, Guid.NewGuid(), UserId.From(owner), "Care Assistant",
            DateTimeOffset.UtcNow);
        item.AddReport(
            by, ModerationReasonCode.AsksForFees, "FeeRequested", detail, "jobs", Guid.NewGuid(),
            DateTimeOffset.UtcNow);

        return item;
    }

    /// <summary>A removal that two members of staff agreed on, and that its owner may still appeal.</summary>
    private static ModerationItem Removed(Guid owner, UserId? by = null)
    {
        var now = DateTimeOffset.UtcNow;
        var item = Reported(owner, UserId.New(), "Said by the reporter.");
        item.Assign(by ?? Moderator, now);
        item.Decide(
            by ?? Moderator, ModerationOutcome.Remove, ModerationReasonCode.AsksForFees,
            "It asks for money before an interview.", now);
        item.CompleteSecondReview(SecondModerator, true, null, "Only for staff: agreed.", now);

        return item;
    }

    private async Task SeedAsync(params object[] rows)
    {
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DiasporaDbContext>();

        foreach (var row in rows)
        {
            // Written as history. Nobody is to act on it a second time.
            (row as IHasDomainEvents)?.ClearDomainEvents();
            db.Add(row);
        }

        await db.SaveChangesAsync();
    }

    private Task<int> ChangeAsync<T>(
        Expression<Func<T, bool>> which, Action<T, Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry<T>> change)
        where T : class =>
        Factory.ReadAsync(async db =>
        {
            foreach (var row in await db.Set<T>().Where(which).ToListAsync())
            {
                change(row, db.Entry(row));
                (row as IHasDomainEvents)?.ClearDomainEvents();
            }

            return await db.SaveChangesAsync();
        });

    /// <summary>What the last decision on a check gave as its reason.</summary>
    private async Task<string?> ReasonAsync(Guid check) => (await CheckAsync(check)).RejectionDetails;

    private Task<ModerationItem> CaseAsync(Guid content) =>
        Factory.ReadAsync(db => db.Set<ModerationItem>().AsNoTracking()
            .Include(row => row.Reports)
            .SingleAsync(row => row.ContentId == content.ToString()));

    private Task<TrustProfile> ProfileAsync(Guid member) =>
        Factory.ReadAsync(db => db.Set<TrustProfile>().AsNoTracking()
            .Include(row => row.Badges)
            .Include(row => row.Countries)
            .SingleAsync(row => row.UserId == UserId.From(member)));

    private async Task<T> RowAsync<T>(Expression<Func<T, bool>> which)
        where T : class =>
        (await RowsAsync(which)).Should().ContainSingle().Subject;

    private Task<List<T>> RowsAsync<T>(Expression<Func<T, bool>> which)
        where T : class =>
        Factory.ReadAsync(db => db.Set<T>().IgnoreQueryFilters().AsNoTracking().Where(which).ToListAsync());

    private static List<IReadOnlyDictionary<string, object?>> Children(
        IReadOnlyDictionary<string, object?> record, string key) =>
        ((IEnumerable)record[key]!).Cast<IReadOnlyDictionary<string, object?>>().ToList();

    private static async Task<JsonElement> DataAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.IsSuccessStatusCode.Should().BeTrue(body);

        using var document = JsonDocument.Parse(body);

        return document.RootElement.GetProperty("data").Clone();
    }
}
