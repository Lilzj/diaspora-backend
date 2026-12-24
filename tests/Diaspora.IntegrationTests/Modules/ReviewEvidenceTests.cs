using System.Net;
using System.Net.Http.Json;
using Diaspora.Contracts.Media.V1;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Media;
using Diaspora.Modules.Media.Domain.Assets;
using Diaspora.Modules.Media.Domain.ValueObjects;
using Diaspora.Modules.Trust.Contracts.V1.Responses;
using Diaspora.Modules.Trust.Domain;
using Diaspora.Persistence;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// What becomes of the files a member sends to be checked, 23 Dec 2026.
/// <para>
/// Media deletes the file of every upload nothing has claimed after two days. Trust named the files of a check and
/// never claimed them, so a check that waited longer than that for a reviewer reached them without its documents.
/// </para>
/// <para>
/// They stay now for as long as the check or an appeal against it is open, and for thirty days after the last answer,
/// which is what the app tells a member where they upload one. After that they go, and so does a photo that was never
/// sent. Nothing is exempt from the sweep because of what it is.
/// </para>
/// </summary>
[Collection(AssortedCollection.Name)]
public sealed class ReviewEvidenceTests : TrustOutcomeTestBase
{
    private const string Appeals = "/api/v1/trust/appeals";

    /// <summary>One answer, whether the file is somebody else's, or gone, or never was.</summary>
    private static readonly Refusal AddItAgain = new(
        HttpStatusCode.BadRequest,
        "trust.document.not-found",
        "We could not find one of the files you added. Please add it again.");

    public ReviewEvidenceTests(CustomWebApplicationFactory factory) : base(factory) { }

    // ── While somebody still has to look ─────────────────────────────────────────────────────

    [Fact]
    public async Task A_document_sent_for_review_is_still_there_for_the_reviewer_two_days_later()
    {
        var sent = await SendAsync(await NewcomerAsync());

        await Factory.SweepAfterAsync(UploadTestDriver.PastTheGrace, sent.Files);

        (await Factory.KeptAsync(sent.Files)).Should().Equal(sent.Files, "nobody has looked at them yet");

        var reviewer = await StaffAsync();

        foreach (var link in await LinksAsync(reviewer, sent.Check))
        {
            link.Should().NotBeNull("the reviewer is given a link to every file that came with the check");

            var read = await reviewer.Client.GetAsync(link);

            read.StatusCode.Should().Be(HttpStatusCode.OK);
            (await read.Content.ReadAsByteArrayAsync()).Should().NotBeEmpty();
        }
    }

    /// <summary>
    /// The staff website opens a link in a new tab, which does not say who follows it. A reviewer who read there that no
    /// such file exists would ask the member for it again.
    /// </summary>
    [Fact]
    public async Task A_reviewer_who_follows_a_link_is_told_that_the_file_was_withheld()
    {
        var member = await NewcomerAsync();

        // By its kind, whatever holds it, and because a check holds it, whatever its kind.
        var (document, selfie) = (await member.Client.UploadIdentityPhotoAsync(), await member.Client.UploadAsync());
        var check = await AskAsync(member, $"{Verifications}/identity", Naming(document, selfie));
        await Factory.ForgetClaimsAsync(document);

        var links = await LinksAsync(await StaffAsync(), check);
        links.Should().HaveCount(2);

        await Factory.ChangeAsync(async db =>
        {
            foreach (var file in new[] { document, selfie })
            {
                (await db.Set<MediaAsset>().SingleAsync(row => row.Id == MediaId.From(file)))
                    .RecordScan(VirusScanResult.Infected("integration-scanner", "Eicar-Test-Signature", DateTimeOffset.UtcNow));
            }
        });

        foreach (var link in links)
        {
            (await Refusal.ReadAsync(await SignedOut().Client.GetAsync(link))).Code.Should().Be(MediaErrorCodes.AssetQuarantined);
        }
    }

    [Fact]
    public async Task A_check_keeps_its_files_for_as_long_as_it_waits()
    {
        var sent = await SendAsync(await NewcomerAsync());

        await DaysPassAsync(100, sent.Check, sent.Files);

        (await Factory.KeptAsync(sent.Files)).Should().Equal(sent.Files);
    }

    /// <summary>
    /// The first files of a check that was sent before checks kept them may be gone by now. The member is not asked for
    /// those again when they send what the reviewer wants.
    /// </summary>
    [Fact]
    public async Task What_a_member_sends_to_a_reviewer_who_asked_for_more_is_kept_too()
    {
        var sent = await SendAsync(await NewcomerAsync());
        await DecideAsync(sent.Check, AskForMore);
        await Factory.ForgetClaimsAsync(sent.Document);
        await Factory.GiveUploadsToAsync((await NewcomerAsync()).Id, sent.Document);
        await Factory.SweepAfterAsync(UploadTestDriver.PastTheGrace, sent.Document);
        (await Factory.IsKeptAsync(sent.Document)).Should().BeFalse("the starting point");

        var added = await sent.Member.Client.UploadIdentityPhotoAsync();
        (await AskAsync(sent.Member, $"{Verifications}/identity", Naming(added, sent.Selfie))).Should().Be(sent.Check);
        await Factory.SweepAfterAsync(UploadTestDriver.PastTheGrace, added);

        (await Factory.KeptAsync(added, sent.Selfie)).Should().Equal(added, sent.Selfie);
        (await Factory.HolderAsync(added)).Should().Be((MediaOwnerType.Verification, sent.Check));
    }

    [Fact]
    public async Task An_appeal_keeps_what_the_check_and_it_were_sent_with_until_it_is_answered_too()
    {
        var sent = await SendAsync(await NewcomerAsync());
        await DecideAsync(sent.Check, Refuse);

        var added = await sent.Member.Client.UploadIdentityPhotoAsync();
        var appeal = await AppealAsync(sent, MediaFileReference.To(added));
        Guid[] files = [.. sent.Files, added];

        await DaysPassAsync(100, sent.Check, files);
        (await Factory.KeptAsync(files)).Should().Equal(files, "somebody has to look at them again");

        await TurnDownAsync(appeal);
        await TidyUpAsync();
        (await Factory.KeptAsync(files)).Should().Equal(files, "the days count from the last answer, which is today's");

        await DaysPassAsync(31, sent.Check, files);
        (await Factory.KeptAsync(files)).Should().BeEmpty();
    }

    /// <summary>They used to be told how many there were, and nothing else.</summary>
    [Fact]
    public async Task Whoever_reviews_an_appeal_can_open_the_files_that_came_with_it_and_that_is_recorded()
    {
        var sent = await SendAsync(await NewcomerAsync());
        await DecideAsync(sent.Check, Refuse);
        var appeal = await AppealAsync(
            sent,
            await sent.Member.Client.UploadDocumentAsync(),
            "additional_supporting_docs.pdf",
            await sent.Member.Client.UploadDocumentAsync());
        var reviewer = await StaffAsync();

        var opened = await OpenAppealAsync(reviewer, appeal);

        opened.EvidenceUrls.Should().HaveCount(2, "the third is only the name of a file");
        foreach (var link in opened.EvidenceUrls)
        {
            (await reviewer.Client.GetByteArrayAsync(link)).Should().NotBeEmpty();
        }

        (await OpenAppealAsync(sent.Member, appeal)).EvidenceUrls.Should().BeEmpty("the links are for the review");

        var trail = await IdentityApiClient.ReadDataAsync<List<Looked>>(
            await (await StaffAsync("Admin")).Client.GetAsync($"/api/v1/platform/audit?entityId={appeal}"));
        trail.Should().ContainSingle(entry => entry.Action == "trust.appeal.read")
            .Which.ActorUserId.Should().Be(reviewer.Id.ToString());
    }

    // ── And no longer ────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(29, true)]
    [InlineData(31, false)]
    public async Task After_the_answer_the_files_stay_for_the_thirty_days_the_app_promises(int days, bool there)
    {
        var sent = await SendAsync(await NewcomerAsync());
        await DecideAsync(sent.Check, Approve);

        await DaysPassAsync(days, sent.Check, sent.Files);

        (await Factory.KeptAsync(sent.Files)).Should().Equal(there ? sent.Files : []);

        // The check still says what it was sent with. It offers no link to a file that is gone.
        (await LinksAsync(await StaffAsync(), sent.Check)).Should().HaveCount(2)
            .And.OnlyContain(link => (link != null) == there);
    }

    /// <summary>The sweep comes by once an hour, so a file can be there for a while after its time is over.</summary>
    [Fact]
    public async Task When_the_thirty_days_are_over_there_is_no_link_even_before_the_sweep_comes_by()
    {
        var sent = await SendAsync(await NewcomerAsync());
        await DecideAsync(sent.Check, Refuse);
        var added = await sent.Member.Client.UploadIdentityPhotoAsync();
        var appeal = await AppealAsync(sent, MediaFileReference.To(added));
        await TurnDownAsync(appeal);
        Guid[] files = [.. sent.Files, added];
        var reviewer = await StaffAsync();

        await MoveBackAsync(sent.Check, 29);
        (await LinksAsync(reviewer, sent.Check)).Should().HaveCount(2).And.NotContainNulls();
        (await OpenAppealAsync(reviewer, appeal)).EvidenceUrls.Should().ContainSingle();

        await MoveBackAsync(sent.Check, 31);
        (await LinksAsync(reviewer, sent.Check)).Should().HaveCount(2).And.OnlyContain(link => link == null);
        (await OpenAppealAsync(reviewer, appeal)).EvidenceUrls.Should().BeEmpty();
        (await Factory.KeptAsync(files)).Should().Equal(files, "no sweep has come by yet");
    }

    [Fact]
    public async Task A_file_two_checks_were_sent_with_stays_for_the_one_that_is_answered_last()
    {
        var sent = await SendAsync(await NewcomerAsync());
        await DecideAsync(sent.Check, Refuse);
        var again = await AskAsync(sent.Member, $"{Verifications}/identity", Naming(sent.Document, sent.Selfie));

        await DaysPassAsync(31, sent.Check, sent.Files);
        (await Factory.KeptAsync(sent.Files)).Should().Equal(sent.Files, "nobody has looked at the second check yet");

        await DecideAsync(again, Approve);
        await DaysPassAsync(31, again, sent.Files);
        (await Factory.KeptAsync(sent.Files)).Should().BeEmpty();
    }

    [Fact]
    public async Task A_photo_of_a_document_that_was_never_sent_goes_after_two_days()
    {
        var unsent = await (await NewcomerAsync()).Client.UploadIdentityPhotoAsync();

        await Factory.SweepAfterAsync(UploadTestDriver.PastTheGrace, unsent);

        (await Factory.IsKeptAsync(unsent)).Should().BeFalse();
    }

    // ── Whose they are ───────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_check_is_taken_in_only_with_the_members_own_uploads()
    {
        var theirs = await (await NewcomerAsync()).Client.UploadIdentityPhotoAsync();
        var member = await NewcomerAsync();
        var own = await member.Client.UploadIdentityPhotoAsync();

        object[] refused =
        [
            Naming(theirs, own),
            Naming(own, theirs),
            Naming(own, Guid.NewGuid()),
            Naming("passport.jpg", MediaFileReference.To(own))
        ];

        foreach (var check in refused)
        {
            var answer = await member.Client.PostAsJsonAsync($"{Verifications}/identity", check, JsonOptions);

            (await Refusal.ReadAsync(answer)).Should().Be(AddItAgain);
        }

        var taken = await Factory.ReadAsync(db => db.Set<VerificationRequest>()
            .CountAsync(check => check.UserId == UserId.From(member.Id)));
        taken.Should().Be(0);

        (await Factory.HolderAsync(theirs)).Should().BeNull();
        (await Factory.HolderAsync(own)).Should().BeNull("nothing is held for a check that was not taken in");
    }

    [Fact]
    public async Task A_check_that_waits_for_more_is_given_only_the_members_own_uploads()
    {
        var theirs = await (await NewcomerAsync()).Client.UploadIdentityPhotoAsync();
        var sent = await SendAsync(await NewcomerAsync());
        await DecideAsync(sent.Check, AskForMore);

        var answer = await sent.Member.Client.PostAsJsonAsync(
            $"{Verifications}/identity", Naming(theirs, sent.Selfie), JsonOptions);

        (await Refusal.ReadAsync(answer)).Should().Be(AddItAgain);
        (await OpenAsync(sent.Member, sent.Check)).Documents.Should().ContainSingle();
        (await Factory.HolderAsync(theirs)).Should().BeNull();
    }

    [Fact]
    public async Task An_appeal_is_taken_in_only_with_the_members_own_uploads()
    {
        var theirs = await (await NewcomerAsync()).Client.UploadIdentityPhotoAsync();
        var sent = await SendAsync(await NewcomerAsync());
        await DecideAsync(sent.Check, Refuse);
        var own = await sent.Member.Client.UploadIdentityPhotoAsync();

        var answer = await FileAppealAsync(sent, MediaFileReference.To(own), MediaFileReference.To(theirs));

        (await Refusal.ReadAsync(answer)).Should().Be(AddItAgain);
        (await OpenAsync(sent.Member, sent.Check)).Verification.Status
            .Should().Be("Rejected", "the answer stands as it did");
        (await Factory.HolderAsync(theirs)).Should().BeNull();
        (await Factory.HolderAsync(own)).Should().BeNull();
    }

    /// <summary>
    /// The app's form sends the name of a file and no file. What the member wrote is what the appeal is about, so it
    /// does not cost them the appeal.
    /// </summary>
    [Fact]
    public async Task An_appeal_that_only_names_a_document_is_taken_in_with_the_files_it_has()
    {
        var sent = await SendAsync(await NewcomerAsync());
        await DecideAsync(sent.Check, Refuse);
        var added = await sent.Member.Client.UploadIdentityPhotoAsync();

        var appeal = await AppealAsync(sent, "additional_supporting_docs.pdf", MediaFileReference.To(added));

        (await Factory.HolderAsync(added)).Should().Be((MediaOwnerType.Verification, appeal));
    }

    // ── What was sent before checks held their files ─────────────────────────────────────────

    [Fact]
    public async Task Files_no_check_holds_yet_are_held_by_the_next_sweep_while_they_are_needed()
    {
        var waiting = await SendAsync(await NewcomerAsync());
        var answered = await SendAsync(await NewcomerAsync());
        var over = await SendAsync(await NewcomerAsync());
        await DecideAsync(answered.Check, Refuse);
        await DecideAsync(over.Check, Refuse);
        await MoveBackAsync(over.Check, 31);

        Guid[] needed = [.. waiting.Files, .. answered.Files];
        await Factory.ForgetClaimsAsync([.. needed, .. over.Files]);

        await Factory.SweepAfterAsync(UploadTestDriver.PastTheGrace, [.. needed, .. over.Files]);

        (await Factory.KeptAsync([.. needed, .. over.Files])).Should().Equal(needed);
        (await Factory.HolderAsync(waiting.Selfie)).Should().Be((MediaOwnerType.Verification, waiting.Check));
        (await Factory.HolderAsync(answered.Document)).Should().Be((MediaOwnerType.Verification, answered.Check));
    }

    // ── Sending, and the days that pass ──────────────────────────────────────────────────────

    private static async Task<Sent> SendAsync(Person member)
    {
        var document = await member.Client.UploadIdentityPhotoAsync();
        var selfie = await member.Client.UploadIdentityPhotoAsync();

        return new Sent(
            member, await AskAsync(member, $"{Verifications}/identity", Naming(document, selfie)), document, selfie);
    }

    private static object Naming(Guid document, Guid selfie) =>
        Naming(MediaFileReference.To(document), MediaFileReference.To(selfie));

    private static object Naming(string document, string selfie) => new
    {
        documentType = "Passport",
        issueCountry = "NG",
        documentReference = document,
        selfieReference = selfie
    };

    private static Task<HttpResponseMessage> FileAppealAsync(Sent sent, params string[] attached) =>
        sent.Member.Client.PostAsJsonAsync(
            Appeals,
            new
            {
                type = "Verification",
                targetId = sent.Check.ToString(),
                reason = "The first photo was blurred. This one is not.",
                additionalDocuments = attached
            },
            JsonOptions);

    private static async Task<Guid> AppealAsync(Sent sent, params string[] attached) =>
        (await IdentityApiClient.ReadDataAsync<Filed>(await FileAppealAsync(sent, attached))).AppealId;

    private async Task TurnDownAsync(Guid appeal) =>
        await SucceededAsync(await (await StaffAsync()).Client.PostAsJsonAsync(
            $"{Appeals}/{appeal}/review",
            new { decision = "Reject", explanation = "The photo is still too dark to read." },
            JsonOptions));

    /// <summary>Lets days pass since a check and any appeal against it were sent, and since each was answered.</summary>
    private async Task DaysPassAsync(int days, Guid check, params Guid[] files)
    {
        await Factory.AgeUploadsAsync(TimeSpan.FromDays(days + 1), files);
        await MoveBackAsync(check, days);
        await TidyUpAsync();
    }

    private async Task MoveBackAsync(Guid check, int days)
    {
        using var scope = Factory.Services.CreateScope();

        var db = scope.ServiceProvider.GetRequiredService<DiasporaDbContext>();
        var then = DateTimeOffset.UtcNow.AddDays(-days);
        DateTimeOffset? answered = then;

        var checks = db.Set<VerificationRequest>().Where(row => row.Id == VerificationRequestId.From(check));
        (await checks.ExecuteUpdateAsync(setters => setters.SetProperty(row => row.SubmittedAt, then))).Should().Be(1);
        await checks.Where(row => row.ReviewedAt != null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.ReviewedAt, answered));

        var target = check.ToString();
        var appeals = db.Set<Appeal>().Where(row => row.TargetId == target);
        await appeals.ExecuteUpdateAsync(setters => setters.SetProperty(row => row.SubmittedAt, then));
        await appeals.Where(row => row.ResolvedAt != null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.ResolvedAt, answered));
    }

    /// <summary>The hourly work: what no review needs is let go of, and then what nothing holds is deleted.</summary>
    private async Task TidyUpAsync()
    {
        await Factory.LetGoOfReviewFilesAsync();
        await Factory.SweepUploadsAsync();
    }

    // ── Reading ──────────────────────────────────────────────────────────────────────────────

    private static async Task<VerificationDetailResponse> OpenAsync(Person reader, Guid check) =>
        await IdentityApiClient.ReadDataAsync<VerificationDetailResponse>(
            await reader.Client.GetAsync($"{Verifications}/{check}"));

    private static async Task<AppealDetailResponse> OpenAppealAsync(Person reader, Guid appeal) =>
        await IdentityApiClient.ReadDataAsync<AppealDetailResponse>(
            await reader.Client.GetAsync($"{Appeals}/{appeal}"));

    /// <summary>The links a reader is given: one for each document of the check, and the one for its selfie.</summary>
    private static async Task<IReadOnlyList<string?>> LinksAsync(Person reader, Guid check)
    {
        var opened = await OpenAsync(reader, check);

        return [.. opened.Documents.Select(document => document.DocumentUrl), opened.SelfieUrl];
    }

    private sealed record Sent(Person Member, Guid Check, Guid Document, Guid Selfie)
    {
        public Guid[] Files => [Document, Selfie];
    }

    private sealed record Filed(Guid AppealId);

    private sealed record Looked(string Action, string? ActorUserId);
}
