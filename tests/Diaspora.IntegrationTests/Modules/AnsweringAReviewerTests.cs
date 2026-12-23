using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.Contracts.Location.V1;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Location.Domain.Residency;
using Diaspora.Modules.Trust;
using Diaspora.Modules.Trust.Domain;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// A reviewer who cannot decide asks the person for more, and the person sends it — 23 Dec 2026.
/// <para>
/// Until this date nobody could. The notice told them to send what was missing, the app opened the form, and the
/// server refused it because the check it answered was still open. A reviewer could not approve from there either,
/// so the only way on was to refuse the check and let the person start again.
/// </para>
/// <para>
/// The form that opens a check is also the answer to it, for as long as the check waits for the person. What a
/// module sends for a business is followed in the suite of each module.
/// </para>
/// </summary>
[Collection(AssortedCollection.Name)]
public sealed class AnsweringAReviewerTests : TrustOutcomeTestBase
{
    private const string Words = "There is nothing on the back of the card.";

    public AnsweringAReviewerTests(CustomWebApplicationFactory factory) : base(factory) { }

    // ── The answer ───────────────────────────────────

    [Theory]
    [InlineData("identity")]
    [InlineData("diaspora")]
    [InlineData("country")]
    public async Task The_same_form_sent_again_is_the_answer(string kind)
    {
        var person = await NewcomerAsync();
        var form = await FormAsync(person, kind);
        var check = await SentAsync(person, kind, form);
        (await AnsweredAtAsync(check)).Should().BeNull("nobody has asked for anything yet");

        await TakeAsync(check);
        await DecideAsync(check, AskForMore);
        var asked = await CheckAsync(check);

        var answer = await FormAsync(person, kind);
        (await SentAsync(person, kind, answer)).Should().Be(check, "it belongs to the check it answers");

        var held = await CheckAsync(check);
        held.Status.Should().Be(VerificationStatus.Pending);
        held.AssignedReviewerId.Should().BeNull("whoever is free takes it");
        held.ReviewDueAt.Should().BeAfter(asked.ReviewDueAt!.Value, "the reviewer has the whole time again");
        held.SubmittedAt.Should().Be(asked.SubmittedAt);
        held.RejectionDetails.Should().BeNull("nothing is asked of the person any more");
        held.SelfieStorageKey.Should().Be(answer.GetValueOrDefault("selfieReference") as string);
        Files(held, VerificationDocumentStatus.Pending).Should().Equal((string)answer["documentReference"]!);
        Files(held, VerificationDocumentStatus.Superseded).Should().BeEquivalentTo(
            new[] { "documentReference", "selfieReference" }.Select(field => form.GetValueOrDefault(field)).OfType<string>(),
            "the reviewer may want to compare, and a deletion has to find them");

        var answeredAt = await AnsweredAtAsync(check);
        answeredAt.Should().BeAfter(asked.SubmittedAt, "the queue shows which ones came back");

        var read = await ReadCheckAsync(await ReviewerAsync(), check);
        read.Documents[0].UploadedAt.Should().Be(answeredAt!.Value, "what the reviewer has not seen comes first");
        read.Reviews.Select(step => (step.FromStatus, step.ToStatus, step.Notes)).Should().Equal(
            ("UnderReview", "NeedMoreInfo", Wanted),
            ("NeedMoreInfo", "Pending", null));

        await DecideAsync(check, Approve);

        (await AccessAsync(person)).Should().Be("Verified");
    }

    [Fact]
    public async Task What_the_form_leaves_out_stays_as_it_was()
    {
        var person = await NewcomerAsync();
        var form = await FormAsync(person, "country");
        form["expertiseAreas"] = new[] { "Housing" };
        var check = await SentAsync(person, "country", form);
        await DecideAsync(check, AskForMore);

        (await AskAsync(person, Verifications, new
        {
            type = "Country",
            documents = new[] { new { documentType = "BankStatement", documentReference = await person.Client.UploadDocumentAsync() } }
        })).Should().Be(check);

        var held = await CheckAsync(check);
        held.TargetCountry.Should().Be("MU");
        held.ArrivalDate.Should().Be(new DateOnly(2020, 3, 1));
        held.ExpertiseAreas.Should().Equal("Housing");
        held.Documents.Should().HaveCount(2).And.OnlyContain(
            document => document.Status == VerificationDocumentStatus.Pending, "one kind does not replace another");
    }

    /// <summary>Location says that a country is under review until it hears about that country again.</summary>
    [Fact]
    public async Task An_answer_about_another_country_moves_the_check_there()
    {
        var person = await NewcomerAsync();
        var check = await AskAboutACountryAsync(person, "MU");
        await DecideAsync(check, AskForMore);

        (await AskAboutACountryAsync(person, "CA")).Should().Be(check);
        await Factory.DrainOutboxAsync();

        (await CheckAsync(check)).TargetCountry.Should().Be("CA");
        (await CountriesAsync(person)).Should().BeEquivalentTo(new Dictionary<string, ResidencyVerificationState>
        {
            ["MU"] = ResidencyVerificationState.Unverified,
            ["CA"] = ResidencyVerificationState.UnderReview
        });
    }

    [Fact]
    public async Task What_the_person_writes_reaches_the_reviewer()
    {
        var person = await NewcomerAsync();
        var form = await FormAsync(person, "country");
        form["supportingNotes"] = "I moved for work.";
        var check = await SentAsync(person, "country", form);
        await DecideAsync(check, AskForMore);

        // Words can be all there is to say, so a form without a document is an answer as well.
        (await AskAsync(person, Verifications, new { type = "Country", supportingNotes = Words })).Should().Be(check);

        var staff = await (await ReviewerAsync()).Client.GetStringAsync($"{Verifications}/{check}");
        staff.Should().Contain(Words).And.Contain("I moved for work.");
        (await person.Client.GetStringAsync($"{Verifications}/{check}")).Should().NotContain(Words);
        (await Factory.ExportModuleAsync("Trust", person.Id)).AllValues().Should().Contain(Words);
    }

    [Fact]
    public async Task A_second_question_is_answered_like_the_first()
    {
        var person = await NewcomerAsync();
        var check = await AskAboutThemselvesAsync(person);
        await DecideAsync(check, AskForMore);
        (await AskAboutThemselvesAsync(person)).Should().Be(check);
        await DecideAsync(check, new { decision = "NeedMoreInfo", details = "Please send it again in daylight." });

        (await AskAboutThemselvesAsync(person)).Should().Be(check);

        var held = await CheckAsync(check);
        held.Status.Should().Be(VerificationStatus.Pending);
        Files(held, VerificationDocumentStatus.Pending).Should().ContainSingle();
        Files(held, VerificationDocumentStatus.Superseded).Should().HaveCount(4, "two passports and two selfies");
    }

    // ── What is no answer ───────────────────────────────────

    [Theory]
    [InlineData("Pending")]
    [InlineData("UnderReview")]
    [InlineData("UnderInvestigation")]
    [InlineData("Appealed")]
    public async Task A_form_nobody_is_waiting_for_is_refused(string status)
    {
        var person = await NewcomerAsync();
        var check = await AskAboutThemselvesAsync(person);

        await (status switch
        {
            "UnderReview" => TakeAsync(check),
            "UnderInvestigation" => DecideAsync(check, new { decision = "Escalate" }),
            "Appealed" => RefuseAndAppealAsync(),
            _ => Task.CompletedTask
        });

        await ShouldBeRefusedAsync(person, check, await FormAsync(person, "identity"), status);

        async Task RefuseAndAppealAsync()
        {
            await DecideAsync(check, Refuse);
            await AppealAsync(person, check);
        }
    }

    /// <summary>
    /// A phone that lost the reply sends the form again as it was. The reviewer has read that one, so it does not put
    /// the check back in front of them.
    /// </summary>
    [Fact]
    public async Task A_form_that_was_sent_before_is_refused()
    {
        var person = await NewcomerAsync();
        var form = await FormAsync(person, "identity");
        var check = await SentAsync(person, "identity", form);
        await DecideAsync(check, AskForMore);
        await ShouldBeRefusedAsync(person, check, form, "NeedMoreInfo");

        var answer = await FormAsync(person, "identity");
        (await SentAsync(person, "identity", answer)).Should().Be(check);
        await ShouldBeRefusedAsync(person, check, answer, "Pending");

        await DecideAsync(check, AskForMore);
        await ShouldBeRefusedAsync(person, check, form, "NeedMoreInfo");
        await ShouldBeRefusedAsync(person, check, answer, "NeedMoreInfo");
    }

    /// <summary>
    /// These are refused by a rule when they open a check. Here that would throw away everything the reviewer has read,
    /// so the person is told at once instead, and can send another.
    /// </summary>
    [Theory]
    [InlineData("identity", "expiryDate", "2020-01-01", "expired")]
    [InlineData("diaspora", "residenceCountry", "NG", "outside")]
    public async Task An_answer_the_rules_turn_down_leaves_the_check_waiting(
        string kind, string field, string value, string because)
    {
        var person = await NewcomerAsync();
        var check = await SentAsync(person, kind, await FormAsync(person, kind));
        await DecideAsync(check, AskForMore);

        var answer = await FormAsync(person, kind);
        answer[field] = value;
        await ShouldBeRefusedAsync(person, check, answer, "NeedMoreInfo", HttpStatusCode.BadRequest, because);

        (await SentAsync(person, kind, await FormAsync(person, kind))).Should().Be(check);
    }

    /// <summary>The first document may run out while the check waits. That is what the new one is for.</summary>
    [Fact]
    public async Task A_first_document_that_has_run_out_since_does_not_sink_the_answer()
    {
        var person = await NewcomerAsync();
        var check = await AskAboutThemselvesAsync(person);
        await DecideAsync(check, AskForMore);
        await RunOutAsync(check);

        (await AskAsync(person, Verifications, new
        {
            type = "Identity",
            documents = new[] { new { documentType = "NationalId", documentReference = await person.Client.UploadDocumentAsync() } }
        })).Should().Be(check);

        (await CheckAsync(check)).Status.Should().Be(VerificationStatus.Pending);
    }

    // ── The account ───────────────────────────────────

    /// <summary>
    /// The account moved when the check was sent. Somebody who has been verified by another check since, or refused
    /// one, stays there.
    /// </summary>
    [Theory]
    [InlineData("VerificationPending")]
    [InlineData("VerificationUnderReview")]
    [InlineData("LimitedAccess")]
    [InlineData("Verified")]
    public async Task An_answer_does_not_move_the_account(string standing)
    {
        var person = await NewcomerAsync();
        var check = await AskAboutACountryAsync(person, "MU");

        await (standing switch
        {
            "VerificationUnderReview" => TakeAsync(check),
            "LimitedAccess" => DecideAsync(await AskAboutThemselvesAsync(person), Refuse),
            "Verified" => DecideAsync(await AskAboutThemselvesAsync(person), Approve),
            _ => Task.CompletedTask
        });

        await DecideAsync(check, AskForMore);
        (await AccessAsync(person)).Should().Be(standing, "the starting point");
        var announced = await AnnouncedAsync(person.Id);
        var told = await NoticesAsync(person, check);

        (await AskAboutACountryAsync(person, "MU")).Should().Be(check);
        await Factory.DrainOutboxAsync();

        (await AccessAsync(person)).Should().Be(standing);
        (await AnnouncedAsync(person.Id)).Should().Equal(announced);
        (await NoticesAsync(person, check)).Should().Equal(told);
    }

    /// <summary>The reviewer takes the check a second time, and the account has been under review since the first.</summary>
    [Fact]
    public async Task Taking_an_answered_check_announces_nothing_again()
    {
        var person = await NewcomerAsync();
        var check = await AskAboutThemselvesAsync(person);
        await TakeAsync(check);
        await DecideAsync(check, AskForMore);
        (await AskAboutThemselvesAsync(person)).Should().Be(check);
        var announced = await AnnouncedAsync(person.Id);

        await TakeAsync(check);

        (await CheckAsync(check)).Status.Should().Be(VerificationStatus.UnderReview);
        (await AccessAsync(person)).Should().Be("VerificationUnderReview");
        (await AnnouncedAsync(person.Id)).Should().Equal(announced);
    }

    // ── Sending ───────────────────────────────────

    /// <summary>What the app sends from each of its three forms, with files the person has just uploaded.</summary>
    private static async Task<Dictionary<string, object?>> FormAsync(Person person, string kind) => kind switch
    {
        "identity" => new()
        {
            ["documentType"] = "Passport",
            ["issueCountry"] = "NG",
            ["documentReference"] = await person.Client.UploadDocumentAsync(),
            ["selfieReference"] = await person.Client.UploadDocumentAsync()
        },
        "diaspora" => new()
        {
            ["nationality"] = "NG",
            ["residenceCountry"] = "MU",
            ["documentType"] = "ResidencePermit",
            ["issueCountry"] = "MU",
            ["documentReference"] = await person.Client.UploadDocumentAsync(),
            ["selfieReference"] = await person.Client.UploadDocumentAsync()
        },
        _ => new()
        {
            ["countryCode"] = "MU",
            ["documentType"] = "UtilityBill",
            ["documentReference"] = await person.Client.UploadDocumentAsync(),
            ["arrivalDate"] = "2020-03-01"
        }
    };

    private static Task<Guid> SentAsync(Person person, string kind, object form) =>
        AskAsync(person, $"{Verifications}/{kind}", form);

    /// <summary>Sends a form that is no answer, and looks for anything it left behind.</summary>
    private async Task ShouldBeRefusedAsync(
        Person person,
        Guid check,
        Dictionary<string, object?> form,
        string status,
        HttpStatusCode code = HttpStatusCode.Conflict,
        string because = TrustErrorCodes.VerificationDuplicate)
    {
        var waiting = await CheckAsync(check);
        waiting.Status.ToString().Should().Be(status, "the starting point");
        var before = await RecordOfAsync(check);

        var answered = await person.Client.PostAsJsonAsync($"{Verifications}/{waiting.Type}", form, JsonOptions);

        answered.StatusCode.Should().Be(code);
        (await answered.Content.ReadAsStringAsync()).Should().Contain(because);
        (await RecordOfAsync(check)).Should().Equal(before);
    }

    // ── Looking ───────────────────────────────────

    private static IEnumerable<string> Files(VerificationRequest check, VerificationDocumentStatus status) =>
        check.Documents.Where(document => document.Status == status).Select(document => document.StorageKey);

    /// <summary>
    /// When the queue says that a check was answered. Every page of it is read: the suite shares one database.
    /// </summary>
    private async Task<DateTimeOffset?> AnsweredAtAsync(Guid check)
    {
        var reviewer = await ReviewerAsync();

        for (var page = 1; ; page++)
        {
            using var queue = JsonDocument.Parse(await reviewer.Client.GetStringAsync(
                $"{Verifications}/queue?status=Pending&pageSize=50&page={page}"));
            var data = queue.RootElement.GetProperty("data");

            foreach (var row in data.GetProperty("items").EnumerateArray())
            {
                if (row.GetProperty("verificationId").GetGuid() == check)
                {
                    return row.TryGetProperty("answeredAt", out var at) && at.ValueKind != JsonValueKind.Null
                        ? at.GetDateTimeOffset()
                        : null;
                }
            }

            data.GetProperty("hasNextPage").GetBoolean().Should().BeTrue("the check waits for a reviewer");
        }
    }

    /// <summary>What Location says about each country the person was checked for.</summary>
    private async Task<Dictionary<string, ResidencyVerificationState>> CountriesAsync(Person person)
    {
        var id = UserId.From(person.Id);

        return (await Factory.ReadAsync(db => db.Set<VerifiedResidency>().AsNoTracking()
                .Where(row => row.UserId == id).ToListAsync()))
            .ToDictionary(row => row.CountryCode.Value, row => row.State);
    }

    /// <summary>Puts the end of every document on a check behind us.</summary>
    private async Task RunOutAsync(Guid check)
    {
        var id = VerificationRequestId.From(check);

        (await Factory.ReadAsync(db => db.Set<VerificationDocument>()
            .Where(document => document.RequestId == id)
            .ExecuteUpdateAsync(setters => setters.SetProperty(
                document => document.ExpiresOn, (DateOnly?)new DateOnly(2020, 1, 1))))).Should().Be(1);
    }
}
