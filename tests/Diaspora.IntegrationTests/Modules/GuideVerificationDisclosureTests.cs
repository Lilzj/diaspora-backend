using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Guides.Contracts.V1.Responses;
using FluentAssertions;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// What a guide's page says about the check on it, and to whom — 22 Dec 2026.
/// <para>
/// A check that is still open or was taken back is between the author and the safety team. The page kept the
/// reason to the author and sent the state to everybody, signed in or not. A reader is told what is proven
/// now. The author and staff are told how the check stands, with the sentence the reviewer wrote.
/// </para>
/// </summary>
[Collection(AssortedCollection.Name)]
public sealed class GuideVerificationDisclosureTests : PooledIdentityTestBase
{
    private const string Root = "/api/v1/guides";
    private const string Code = "SUSPECTED_FRAUD";
    private const string Sentence = "The office this guide sends people to does not exist.";
    private const string FirstWords = "Please check this one.";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>What a reader is told of a guide nobody ever checked, and so of any check they are not told about.</summary>
    private static readonly GuideTrustMarkResponse NeverChecked = new() { State = "None" };

    public GuideVerificationDisclosureTests(CustomWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task A_check_taken_back_is_told_to_the_author_and_to_no_other_reader()
    {
        var staff = await StaffAsync("Moderator");
        var author = await MemberAsync();
        var guide = await PublishAsync(author);
        var path = $"{Root}/{guide.GuideId}";

        var others = new[] { await MemberAsync(), Factory.CreateClient() };

        var check = await OpenCheckAsync(author, staff, guide.GuideId);
        await OnlyTheAuthorAndStaffReadAsync("Pending", reason: null);

        await DecideAsync(staff, check, "Approve");

        var (granted, _) = await ReadAsync(author, path);
        granted.TrustMark.State.Should().Be("Verified");
        granted.TrustMark.VerifiedAt.Should().NotBeNull();

        foreach (var reader in others)
        {
            (await ReadAsync(reader, path)).Page.TrustMark.Should().Be(granted.TrustMark, "a current grant is for everybody");
        }

        await DecideAsync(staff, check, "Revoke");
        await OnlyTheAuthorAndStaffReadAsync("Revoked", Sentence);

        async Task OnlyTheAuthorAndStaffReadAsync(string state, string? reason)
        {
            // The author is told, so the silence below is a choice and not a decision that never arrived.
            foreach (var reader in new[] { author, staff })
            {
                (await ReadAsync(reader, path)).Page.TrustMark
                    .Should().Be(new GuideTrustMarkResponse { State = state, Reason = reason });
            }

            foreach (var reader in others)
            {
                foreach (var page in new[] { path, $"{Root}/slug/{guide.Slug}" })
                {
                    var (seen, body) = await ReadAsync(reader, page);

                    body.Should().NotContain(state).And.NotContain(Code).And.NotContain(Sentence);
                    seen.TrustMark.Should().Be(NeverChecked);
                }

                var listed = await BodyAsync(await reader.GetAsync($"{Root}?q={Uri.EscapeDataString(guide.Title)}"));
                listed.Should().Contain(guide.GuideId.ToString(), "the guide is still in the list");
                listed.Should().NotContain(state).And.NotContain(Code).And.NotContain(Sentence);
            }
        }
    }

    /// <summary>
    /// It is an answer, so the author stops waiting and reads what is missing. It is no mark, and the rest is
    /// approved on the same check, so the guide has to remember which one it was.
    /// </summary>
    [Fact]
    public async Task Part_of_a_check_marks_no_guide_until_the_rest_is_approved()
    {
        var staff = await StaffAsync("Moderator");
        var author = await MemberAsync();
        var guide = await PublishAsync(author);
        var path = $"{Root}/{guide.GuideId}";
        var reader = Factory.CreateClient();

        var check = await OpenCheckAsync(author, staff, guide.GuideId);
        await DecideAsync(staff, check, "PartiallyApprove");

        (await ReadAsync(author, path)).Page.TrustMark
            .Should().Be(new GuideTrustMarkResponse { State = "None", Reason = Sentence });
        (await ReadAsync(reader, path)).Page.TrustMark.Should().Be(NeverChecked);

        await DecideAsync(staff, check, "Approve");

        (await ReadAsync(reader, path)).Page.TrustMark.State.Should().Be("Verified");
    }

    [Theory]
    [InlineData("PartiallyApprove")]
    [InlineData("Reject")]
    public async Task An_author_can_send_what_was_missing_and_ask_again(string answer)
    {
        var staff = await StaffAsync("Moderator");
        var author = await MemberAsync();
        var guide = await PublishAsync(author);

        var first = await OpenCheckAsync(author, staff, guide.GuideId);
        await DecideAsync(staff, first, answer);

        var second = await OpenCheckAsync(author, staff, guide.GuideId);
        second.Should().NotBe(first, "nobody looks at a check again once it has its answer");
        await DecideAsync(staff, second, "Approve");

        (await ReadAsync(Factory.CreateClient(), $"{Root}/{guide.GuideId}")).Page.TrustMark.State
            .Should().Be("Verified");
    }

    /// <summary>
    /// A guide is asked about in words, so words are an answer. The same words again are the first ask, delivered twice.
    /// </summary>
    [Fact]
    public async Task An_author_answers_a_reviewer_by_asking_again()
    {
        var staff = await StaffAsync("Moderator");
        var author = await MemberAsync();
        var guide = await PublishAsync(author);
        var path = $"{Root}/{guide.GuideId}";

        var check = await OpenCheckAsync(author, staff, guide.GuideId);
        await DecideAsync(staff, check, "NeedMoreInfo");
        (await ReadAsync(author, path)).Page.TrustMark.State.Should().Be("Pending", "nothing has been decided");

        (await AskAsync(author, guide.GuideId, FirstWords)).StatusCode.Should().Be(HttpStatusCode.Conflict);

        var answered = await AskAsync(author, guide.GuideId, "The office moved in May. Its new address is in the guide.");
        await BodyAsync(answered);

        var standing = await IdentityApiClient.ReadDataAsync<GuideVerificationStatusResponse>(answered);
        standing.VerificationId.Should().Be(check);
        standing.State.Should().Be("Pending");

        await DecideAsync(staff, check, "Approve");

        (await ReadAsync(Factory.CreateClient(), path)).Page.TrustMark.State.Should().Be("Verified");
    }

    /// <summary>Featuring a guide and noting it answer with the guide, and only staff can do either.</summary>
    [Fact]
    public async Task Staff_who_act_on_a_guide_are_answered_with_the_real_state()
    {
        var staff = await StaffAsync("Admin");
        var author = await MemberAsync();
        var guide = await PublishAsync(author);
        var path = $"{Root}/{guide.GuideId}";

        var check = await OpenCheckAsync(author, staff, guide.GuideId);
        await DecideAsync(staff, check, "Approve");
        await DecideAsync(staff, check, "Revoke");

        var answers = new[]
        {
            await staff.PutAsync($"{path}/featured", content: null),
            await staff.DeleteAsync($"{path}/featured"),
            await staff.PostAsJsonAsync($"{path}/moderation-notes", new { note = "Asked the author for a source." }, JsonOptions)
        };

        var told = new List<GuideTrustMarkResponse>();
        foreach (var answer in answers)
        {
            told.Add((await ReadAsync(answer)).Page.TrustMark);
        }

        told.Should().AllBeEquivalentTo(new GuideTrustMarkResponse { State = "Revoked", Reason = Sentence });
    }

    // ── Reading ──────────────────────────────────────────────────────────────────────────────

    /// <summary>The page twice over: as the contract types it, and as the bytes that were sent.</summary>
    private static async Task<(GuideResponse Page, string Body)> ReadAsync(HttpClient reader, string path) =>
        await ReadAsync(await reader.GetAsync(path));

    private static async Task<(GuideResponse Page, string Body)> ReadAsync(HttpResponseMessage response)
    {
        var body = await BodyAsync(response);

        return (await IdentityApiClient.ReadDataAsync<GuideResponse>(response), body);
    }

    private static async Task<string> BodyAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.IsSuccessStatusCode.Should().BeTrue($"the request should succeed, got {(int)response.StatusCode}: {body}");

        return body;
    }

    // ── Seeding ──────────────────────────────────────────────────────────────────────────────

    private async Task<HttpClient> MemberAsync() => Signed((await RegisterVerifiedMemberAsync()).Auth.Tokens.AccessToken);

    private async Task<HttpClient> StaffAsync(string role) => Signed((await SignInAsRoleAsync(role)).Auth.Tokens.AccessToken);

    private HttpClient Signed(string token)
    {
        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        return client;
    }

    internal static async Task<GuideResponse> PublishAsync(HttpClient author)
    {
        var title = $"Renewing a passport in Abuja {Guid.NewGuid():N}";

        var (draft, _) = await ReadAsync(await author.PostAsJsonAsync(
            Root, new { title, categoryKey = "immigration", language = "en", countryCode = "NG" }, JsonOptions));

        await BodyAsync(await author.PutAsJsonAsync($"{Root}/{draft.GuideId}", new
        {
            title,
            countryCode = "NG",
            sections = new[]
            {
                new
                {
                    sectionId = Guid.NewGuid(),
                    title = "What to do",
                    order = 0,
                    blocks = new[]
                    {
                        new { blockId = Guid.NewGuid(), kind = "Markdown", order = 0, content = "Bring the old passport." }
                    }
                }
            }
        }, JsonOptions));

        return (await ReadAsync(await author.PostAsJsonAsync(
            $"{Root}/{draft.GuideId}/publish", new { revisionNotes = "First edition." }, JsonOptions))).Page;
    }

    private static Task<HttpResponseMessage> AskAsync(HttpClient author, Guid guideId, string notes) =>
        author.PostAsJsonAsync($"{Root}/{guideId}/verification", new { notes }, JsonOptions);

    /// <summary>The author asks for the check, a reviewer takes it up, and this gives back the case.</summary>
    private static async Task<Guid> OpenCheckAsync(HttpClient author, HttpClient staff, Guid guideId)
    {
        var asked = await AskAsync(author, guideId, FirstWords);
        await BodyAsync(asked);

        var check = (await IdentityApiClient.ReadDataAsync<GuideVerificationStatusResponse>(asked)).VerificationId!.Value;
        await BodyAsync(await staff.PostAsJsonAsync($"/api/v1/trust/verifications/{check}/assign", new { }));

        return check;
    }

    /// <summary>Decides it the way a reviewer does, and lets the decision travel back to the guide.</summary>
    private async Task DecideAsync(HttpClient staff, Guid check, string decision)
    {
        await BodyAsync(await staff.PostAsJsonAsync(
            $"/api/v1/trust/verifications/{check}/review",
            new { decision, rejectionReason = Code, details = Sentence }));

        await Factory.DrainOutboxAsync();
    }
}
