using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.Contracts.Identity.V1.Events;
using Diaspora.Contracts.Identity.V1.Requests;
using Diaspora.Contracts.Identity.V1.Responses;
using Diaspora.Contracts.Trust.V1.Events;
using Diaspora.Domain.Abstractions;
using Diaspora.Modules.Trust.Application.Services;
using Diaspora.Modules.Trust.Contracts.V1.Responses;
using Diaspora.Modules.Trust.Domain;
using Diaspora.Modules.Trust.Persistence;
using Diaspora.Persistence;
using Diaspora.Platform.Messaging.Outbox.Model;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Diaspora.IntegrationTests.Common;

/// <summary>
/// People, a reviewer and Trust's decisions, for the suites that follow a check from the moment a module
/// asks for it to what its page then says.
/// <para>
/// One HTTP client for each person. These tests are about several people reading one page at the same moment,
/// and a single client signing in as each of them in turn hides whose answer is being asserted.
/// </para>
/// </summary>
public abstract class TrustOutcomeTestBase : PooledIdentityTestBase
{
    protected const string Verifications = "/api/v1/trust/verifications";

    /// <summary>The accounts of members, as staff reach them.</summary>
    protected const string Accounts = "/api/v1/admin/accounts";

    /// <summary>What everybody in these suites is called on their account, and so on their identity check.</summary>
    protected const string OwnName = "Amara Okafor";

    /// <summary>What staff write about an account they stop.</summary>
    protected const string StaffNote = "Asked three buyers to pay outside the platform.";

    protected static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>A reviewer's decisions, as the review screen sends them.</summary>
    protected static readonly object Approve = new { decision = "Approve", notes = "The documents check out." };

    /// <summary>What the reviewer writes for the person when only part of a check is approved.</summary>
    protected const string StillNeeded = "The photo of the back of the card is missing.";

    protected static readonly object ApproveInPart = new
    {
        decision = "PartiallyApprove",
        notes = "The name checks out.",
        details = StillNeeded
    };

    protected static readonly object Refuse = new
    {
        decision = "Reject",
        rejectionReason = "SUSPECTED_FRAUD",
        details = "The certificate has been altered."
    };

    protected static readonly object Withdraw = new { decision = "Revoke", details = "The register has struck it off." };

    /// <summary>What the reviewer writes for the person when they cannot decide without it.</summary>
    protected const string Wanted = "Please send a photo of the back of the card.";

    protected static readonly object AskForMore = new { decision = "NeedMoreInfo", details = Wanted };

    private Person? _reviewer;

    protected TrustOutcomeTestBase(CustomWebApplicationFactory factory) : base(factory) { }

    protected sealed record Person(Guid Id, HttpClient Client);

    // ── People ───────────────────────────────────────────────────────────────────────────────

    protected async Task<Person> MemberAsync()
    {
        var (_, auth) = await RegisterVerifiedMemberAsync();

        return SignedInAs(auth.User.Id, auth.Tokens.AccessToken);
    }

    /// <summary>Somebody who has confirmed a phone number and nothing else, so only Trust can verify them.</summary>
    protected async Task<Person> NewcomerAsync()
    {
        var (_, auth) = await RegisterAndVerifyAsync();

        return SignedInAs(auth.User.Id, auth.Tokens.AccessToken);
    }

    protected async Task<Person> StaffAsync(string role = "Moderator")
    {
        var (id, auth) = await SignInAsRoleAsync(role);

        return SignedInAs(id, auth.Tokens.AccessToken);
    }

    /// <summary>Somebody who has not signed in.</summary>
    protected Person SignedOut() => new(Guid.Empty, Factory.CreateClient());

    protected Person SignedInAs(Guid id, string token)
    {
        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        return new Person(id, client);
    }

    /// <summary>The member, on a session of their own: staff end the ones somebody had when they stop an account.</summary>
    protected async Task<Person> SignInAsync(string phone)
    {
        using var client = Factory.CreateClient();

        var auth = await IdentityApiClient.ReadDataAsync<AuthenticationResponse>(
            await new IdentityApiClient(client).LoginAsync(
                new LoginRequest { Email = EmailFor(phone), Password = ValidPassword }));

        return SignedInAs(auth.User.Id, auth.Tokens.AccessToken);
    }

    /// <summary>Changes what somebody is called on their account.</summary>
    protected static async Task TakeTheNameAsync(Person person, string name) =>
        await SucceededAsync(await new IdentityApiClient(person.Client).UpdateProfileAsync(new UpdateProfileRequest
        {
            FullName = name,
            Nationality = "NG",
            CountryOfResidence = "CA",
            PreferredLanguage = "en",
            PreferredTimeZone = "UTC"
        }));

    // ── What staff do to an account ──────────────────────────────────────────────────────────

    protected Task SuspendAsync(Guid member, Person first, Person second) =>
        CarryOutAsync($"{Accounts}/{member}/suspend", new { reasonCode = "FraudOrScam", reason = StaffNote }, first, second);

    /// <summary>One member of staff proposes it, and a second confirms it.</summary>
    protected async Task CarryOutAsync(string route, object request, Person first, Person second)
    {
        var proposal = await IdentityApiClient.ReadDataAsync<AccountActionProposalResponse>(
            await first.Client.PostAsJsonAsync(route, request, JsonOptions));

        await SucceededAsync(await second.Client.PostAsJsonAsync(
            $"/api/v1/admin/account-actions/{proposal.Id}/confirm", new { note = "Read the reports. Agreed." }, JsonOptions));

        await Factory.DrainOutboxAsync();
    }

    // ── Asking about oneself ─────────────────────────────────────────────────────────────────

    protected static async Task<Guid> AskAboutThemselvesAsync(Person person) =>
        await AskAsync(person, $"{Verifications}/identity", new
        {
            documentType = "Passport",
            issueCountry = "NG",
            documentReference = await person.Client.UploadDocumentAsync(),
            selfieReference = await person.Client.UploadDocumentAsync()
        });

    /// <param name="person">Who asks.</param>
    /// <param name="countryCode">Where they say they live.</param>
    /// <param name="document">A photo they uploaded earlier. Left out, they upload one now.</param>
    protected static async Task<Guid> AskAboutACountryAsync(Person person, string countryCode, string? document = null) =>
        await AskAsync(person, $"{Verifications}/country", new
        {
            countryCode,
            documentType = "UtilityBill",
            documentReference = document ?? await person.Client.UploadDocumentAsync(),
            arrivalDate = new DateOnly(2020, 3, 1)
        });

    /// <summary>A check on a business or an organisation, asked for on Trust's own form.</summary>
    protected static async Task<Guid> AskAboutSomethingTheyRunAsync(Person person, string type) =>
        await AskAsync(person, Verifications, new
        {
            type,
            documents = new[]
            {
                new
                {
                    documentType = "BusinessRegistration",
                    documentReference = await person.Client.UploadDocumentAsync()
                }
            }
        });

    /// <summary>Opens a check and gives its id.</summary>
    protected static async Task<Guid> AskAsync(Person person, string route, object request) =>
        (await IdentityApiClient.ReadDataAsync<Asked>(
            await person.Client.PostAsJsonAsync(route, request, JsonOptions))).VerificationId;

    private sealed record Asked
    {
        public Guid VerificationId { get; init; }
    }

    // ── Decisions ────────────────────────────────────────────────────────────────────────────

    /// <summary>What a module sends with an ask: one document, uploaded by whoever asks.</summary>
    protected static async Task<object> EvidenceAsync(Person person) =>
        Evidence(await person.Client.UploadIdentityPhotoAsync());

    protected static object Evidence(Guid document) => new { evidenceMediaIds = new[] { document } };

    /// <summary>The same with the kind of paper each file is, for a check that asks for it (24 Dec 2026).</summary>
    protected static object Papers(params (Guid File, string Kind)[] papers) => new
    {
        documents = papers.Select(paper => new { mediaId = paper.File, documentType = paper.Kind }).ToArray()
    };

    /// <summary>One new file for each kind of paper.</summary>
    protected static async Task<object> PapersAsync(Person person, params string[] kinds)
    {
        var papers = new List<(Guid File, string Kind)>();

        foreach (var kind in kinds)
        {
            papers.Add((await person.Client.UploadIdentityPhotoAsync(), kind));
        }

        return Papers([.. papers]);
    }

    /// <summary>The reviewer who decides everything in one test.</summary>
    protected async Task<Person> ReviewerAsync() => _reviewer ??= await StaffAsync();

    /// <summary>Decides a case the way a reviewer does, and lets the decision travel to whoever asked.</summary>
    /// <param name="verificationId">The case.</param>
    /// <param name="decision">What the reviewer sends.</param>
    /// <param name="meanwhile">
    /// What happens while the decision is still on its way, and is heard before it (24 Dec 2026). What Trust says about one
    /// check arrives in order. Nothing puts two checks in order: a message that failed once waits for its next try, and
    /// the others go on without it.
    /// </param>
    protected async Task DecideAsync(Guid verificationId, object decision, Func<Task>? meanwhile = null)
    {
        var reviewer = await ReviewerAsync();

        await SucceededAsync(await reviewer.Client.PostAsJsonAsync(
            $"{Verifications}/{verificationId}/review", decision, JsonOptions));

        if (meanwhile is not null)
        {
            await DeliverNoSoonerThanAsync(verificationId, DateTimeOffset.UtcNow.AddHours(1));
            await meanwhile();
            await DeliverNoSoonerThanAsync(verificationId, DateTimeOffset.UtcNow);
        }

        await Factory.DrainOutboxAsync();
    }

    /// <summary>Sets when the news of one check may next be delivered, as a failed delivery does.</summary>
    private async Task DeliverNoSoonerThanAsync(Guid verificationId, DateTimeOffset due)
    {
        var aboutTheCheck = $"{nameof(VerificationApprovedIntegrationEvent.VerificationId)}:{verificationId}";

        using var scope = Factory.Services.CreateScope();

        var waiting = await scope.ServiceProvider.GetRequiredService<DiasporaDbContext>()
            .Set<OutboxMessage>()
            .Where(message => message.PartitionKey == aboutTheCheck && message.State == OutboxState.Pending)
            .ExecuteUpdateAsync(setters => setters.SetProperty(
                message => message.NextAttemptAt, (DateTimeOffset?)due));

        waiting.Should().BePositive("a decision is always announced");
    }

    /// <summary>The reviewer takes a check out of the queue, so that it is under review.</summary>
    protected async Task TakeAsync(Guid verificationId)
    {
        var reviewer = await ReviewerAsync();

        await SucceededAsync(await reviewer.Client.PostAsync(
            $"{Verifications}/{verificationId}/assign", content: null));

        await Factory.DrainOutboxAsync();
    }

    /// <summary>
    /// A reviewer asks for more about something a module sent, and whoever runs it asks through the module again
    /// (23 Dec 2026). What Trust already has answers nobody, because a message can be delivered twice.
    /// </summary>
    /// <param name="person">Whoever asked for the check.</param>
    /// <param name="check">A check that was opened with one document.</param>
    /// <param name="askAgain">Asks through the module once more, with the document it is given.</param>
    protected async Task SendWhatWasAskedForAsync(
        Person person, Guid check, Func<Guid, Task<HttpResponseMessage>> askAgain)
    {
        await DecideAsync(check, AskForMore);

        var sent = (await CheckAsync(check)).Documents.Single().MediaId!.Value;
        var missing = await person.Client.UploadIdentityPhotoAsync();

        (await askAgain(sent)).StatusCode.Should().Be(HttpStatusCode.Conflict, "the reviewer has read that one");
        await ShouldHoldAsync(VerificationStatus.NeedMoreInfo, sent);

        await SucceededAsync(await askAgain(missing));
        await Factory.DrainOutboxAsync();
        await ShouldHoldAsync(VerificationStatus.Pending, sent, missing);

        (await askAgain(missing)).StatusCode.Should().Be(HttpStatusCode.Conflict, "nobody is waiting for it any more");
        await ShouldHoldAsync(VerificationStatus.Pending, sent, missing);

        async Task ShouldHoldAsync(VerificationStatus status, params Guid[] files)
        {
            var held = await CheckAsync(check);

            held.Status.Should().Be(status);
            held.Documents.Select(document => document.MediaId!.Value).Should().BeEquivalentTo(files);
        }
    }

    /// <summary>
    /// Lets a granted check run out. Through the aggregate, because nothing on the platform expires one yet:
    /// the kinds these suites ask for have no lifetime, and nothing acts on the kinds that have one.
    /// </summary>
    protected async Task LapseAsync(Guid verificationId)
    {
        using (var scope = Factory.Services.CreateScope())
        {
            var granted = await scope.ServiceProvider.GetRequiredService<DiasporaDbContext>()
                .Set<VerificationRequest>()
                .Include(request => request.Documents)
                .SingleAsync(request => request.Id == VerificationRequestId.From(verificationId));

            granted.Expire(DateTimeOffset.UtcNow);

            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        }

        await Factory.DrainOutboxAsync();
    }

    /// <summary>
    /// Decides a case and tells nobody: how every case that was decided before the module that asked
    /// listened for the answer looks today.
    /// </summary>
    protected async Task DecideUnheardAsync(Guid verificationId)
    {
        using var scope = Factory.Services.CreateScope();

        var decided = await scope.ServiceProvider.GetRequiredService<DiasporaDbContext>()
            .Set<VerificationRequest>()
            .Where(request => request.Id == VerificationRequestId.From(verificationId))
            .ExecuteUpdateAsync(setters => setters.SetProperty(
                request => request.Status, VerificationStatus.Approved));

        decided.Should().Be(1);
    }

    /// <summary>What counts against somebody, worked out the way the hourly sweep does it.</summary>
    protected async Task<IReadOnlyCollection<RiskFactor>> RiskAsync(Person person)
    {
        using var scope = Factory.Services.CreateScope();
        var services = scope.ServiceProvider;
        var member = UserId.From(person.Id);

        (await services.GetRequiredService<MemberRiskAssessor>().ReassessAsync(member, CancellationToken.None))
            .Should().BeTrue();

        return (await services.GetRequiredService<ITrustProfileRepository>().GetByUserAsync(member))!.Risk.Factors;
    }

    /// <summary>Delivers an approval again, with the time Trust first gave it.</summary>
    protected async Task RedeliverApprovalAsync(Guid verificationId, Person asker, string type, DateTimeOffset approvedAt)
    {
        await Factory.PublishFactsAsync(new VerificationApprovedIntegrationEvent
        {
            VerificationId = verificationId,
            UserId = asker.Id,
            VerificationType = type,
            Partial = false,
            ApprovedAt = approvedAt
        });

        await Factory.DrainOutboxAsync();
    }

    // ── Two checks on one page ───────────────────────────────────────────────────────────────

    /// <summary>What becomes of the second check in <see cref="TheFirstCheckStandsAsync"/>.</summary>
    protected const string StillOpen = "still open";

    /// <inheritdoc cref="StillOpen"/>
    protected const string Refused = "refused";

    /// <inheritdoc cref="StillOpen"/>
    protected const string PartlyApproved = "partly approved";

    /// <summary>A page that is checked more than once.</summary>
    /// <param name="Id">What Trust knows it by.</param>
    /// <param name="Owner">Who asks for the checks.</param>
    /// <param name="Ask">Asks for a check through the page, with one file to prove it.</param>
    /// <param name="IsVerified">Whether a reader is shown a badge on it.</param>
    protected sealed record CheckedPage(
        Guid Id, Person Owner, Func<Guid, Task<HttpResponseMessage>> Ask, Func<Task<bool>> IsVerified);

    /// <summary>Asks for a check on a page, and gives the case. The page itself goes on naming the check it rests on.</summary>
    protected async Task<Guid> AskAboutAsync(CheckedPage page)
    {
        await SucceededAsync(await AskWithANewFileAsync(page));

        return await NewestCheckOnAsync(page.Id);
    }

    private static async Task<HttpResponseMessage> AskWithANewFileAsync(CheckedPage page) =>
        await page.Ask(await page.Owner.Client.UploadIdentityPhotoAsync());

    /// <summary>The case that was opened last about a page.</summary>
    protected async Task<Guid> NewestCheckOnAsync(Guid page)
    {
        var checks = await Factory.ReadAsync(db => db.Set<VerificationRequest>().AsNoTracking()
            .Where(request => request.SubjectId == page)
            .ToListAsync());

        return checks.MaxBy(request => request.SubmittedAt)!.Id.Value;
    }

    /// <summary>
    /// A page keeps its badge while a second check on it is open, and whatever the answer is (the owner, 24 Dec 2026).
    /// The badge goes with the check that gave it.
    /// </summary>
    /// <param name="page">What is checked twice.</param>
    /// <param name="second">What becomes of the second check.</param>
    /// <param name="heardLast">Whether the approval of the first check arrives after all of that.</param>
    protected async Task TheFirstCheckStandsAsync(CheckedPage page, string second, bool heardLast)
    {
        var first = await AskAboutAsync(page);
        var asked = Guid.Empty;

        if (heardLast)
        {
            await DecideAsync(first, Approve, meanwhile: AskAgainAsync);
        }
        else
        {
            await DecideAsync(first, Approve);
            await AskAgainAsync();
        }

        (await page.IsVerified()).Should().BeTrue("the first check stands");

        await DecideAsync(first, Withdraw);

        (await page.IsVerified()).Should().BeFalse("nothing else has been approved");

        if (second == StillOpen)
        {
            await DecideAsync(asked, Approve);

            (await page.IsVerified()).Should().BeTrue("the second check stands");
        }

        async Task AskAgainAsync()
        {
            asked = await AskAboutAsync(page);
            asked.Should().NotBe(first, "nobody looks at a case again once it has its answer");

            (await AskWithANewFileAsync(page)).StatusCode.Should().Be(
                HttpStatusCode.Conflict, "one open check is enough");

            if (second != StillOpen)
            {
                await DecideAsync(asked, second == Refused ? Refuse : ApproveInPart);
            }
        }
    }

    /// <summary>A page checked twice and approved twice loses its badge with the last of the two (24 Dec 2026).</summary>
    protected async Task TheLastCheckTakesTheBadgeAsync(CheckedPage page, bool firstGoesFirst)
    {
        var first = await AskAboutAsync(page);
        await DecideAsync(first, Approve);
        var second = await AskAboutAsync(page);
        await DecideAsync(second, Approve);

        var (one, other) = firstGoesFirst ? (first, second) : (second, first);

        await DecideAsync(one, Withdraw);
        (await page.IsVerified()).Should().BeTrue("the other one stands");

        await DecideAsync(other, Withdraw);
        (await page.IsVerified()).Should().BeFalse("nothing stands any more");
    }

    /// <summary>A page says what stands, in whatever order it hears of its checks (24 Dec 2026).</summary>
    protected async Task TheOrderOfTheNewsChangesNothingAsync(CheckedPage page)
    {
        var first = await AskAboutAsync(page);
        await DecideAsync(first, Approve);

        var second = await AskAboutAsync(page);
        await DecideAsync(second, Approve, meanwhile: () => DecideAsync(first, Withdraw));
        (await page.IsVerified()).Should().BeTrue("the second check stands");

        var third = await AskAboutAsync(page);
        await DecideAsync(third, Approve);
        await DecideAsync(second, Withdraw, meanwhile: () => DecideAsync(third, Withdraw));
        (await page.IsVerified()).Should().BeFalse("nothing stands any more");
    }

    /// <summary>
    /// A page that was deleted can come back, and then it says what stands. So it hears of its check like any other
    /// (24 Dec 2026).
    /// </summary>
    /// <param name="page">What is checked.</param>
    /// <param name="route">Where its owner deletes it.</param>
    /// <param name="isApproval">Whether its check is approved meanwhile. If not, an approved one is withdrawn.</param>
    /// <param name="wayBack">What its owner asks for below that route to have it back, in order.</param>
    protected async Task ADeletedPageHearsOfItsCheckAsync(
        CheckedPage page, string route, bool isApproval, params string[] wayBack)
    {
        var check = await AskAboutAsync(page);

        if (!isApproval)
        {
            await DecideAsync(check, Approve);
        }

        await SucceededAsync(await page.Owner.Client.DeleteAsync(route));
        await DecideAsync(check, isApproval ? Approve : Withdraw);

        foreach (var step in wayBack)
        {
            await SucceededAsync(await page.Owner.Client.PostAsJsonAsync($"{route}/{step}", new { }, JsonOptions));
        }

        (await page.IsVerified()).Should().Be(isApproval);
    }

    /// <summary>
    /// The reviewer of a second check gets what they ask for through the page, which keeps its badge meanwhile
    /// (24 Dec 2026).
    /// </summary>
    protected async Task TheReviewerOfASecondCheckIsAnsweredAsync(CheckedPage page)
    {
        await DecideAsync(await AskAboutAsync(page), Approve);
        var second = await AskAboutAsync(page);

        await SendWhatWasAskedForAsync(page.Owner, second, page.Ask);
        (await page.IsVerified()).Should().BeTrue("the first check stands");

        await DecideAsync(second, Approve);
        (await page.IsVerified()).Should().BeTrue();
    }

    // ── Appeals ──────────────────────────────────────────────────────────────────────────────

    /// <summary>The person appeals against the answer to a check.</summary>
    /// <returns>The appeal.</returns>
    protected static async Task<Guid> AppealAsync(Person person, Guid verificationId)
    {
        var filed = await person.Client.PostAsJsonAsync(
            "/api/v1/trust/appeals",
            new
            {
                type = "Verification",
                targetId = verificationId.ToString(),
                reason = "The register was out of date, and has been corrected since."
            },
            JsonOptions);
        await SucceededAsync(filed);

        using var appeal = JsonDocument.Parse(await filed.Content.ReadAsStringAsync());

        return appeal.RootElement.GetProperty("data").GetProperty("appealId").GetGuid();
    }

    /// <summary>The person appeals, and it is decided.</summary>
    protected async Task DecideAppealAsync(Person person, Guid verificationId, string decision)
    {
        var appealId = await AppealAsync(person, verificationId);

        // Somebody other than the reviewer who decided the check, who may not decide the appeal against it.
        await SucceededAsync(await (await StaffAsync()).Client.PostAsJsonAsync(
            $"/api/v1/trust/appeals/{appealId}/review",
            new { decision, explanation = "The register was read again." },
            JsonOptions));

        await Factory.DrainOutboxAsync();
    }

    // ── What is said afterwards ──────────────────────────────────────────────────────────────

    /// <summary>A check as it is stored, with everything it holds.</summary>
    protected Task<VerificationRequest> CheckAsync(Guid id) =>
        Factory.ReadAsync(db => db.Set<VerificationRequest>().AsNoTracking()
            .Include(row => row.Documents)
            .Include(row => row.Reviews)
            .SingleAsync(row => row.Id == VerificationRequestId.From(id)));

    /// <summary>
    /// Every column of a check, its documents and its history, so that two readings show whether anything was written
    /// in between.
    /// </summary>
    protected Task<List<string>> RecordOfAsync(Guid id) =>
        Factory.ReadAsync(async db =>
        {
            await db.Set<VerificationRequest>()
                .Include(row => row.Documents)
                .Include(row => row.Reviews)
                .SingleAsync(row => row.Id == VerificationRequestId.From(id));

            return db.ChangeTracker.Entries()
                .SelectMany(entry => entry.Properties.Select(property =>
                    $"{entry.Metadata.ShortName()} {entry.Property("Id").CurrentValue} "
                    + $"{property.Metadata.Name}: {JsonSerializer.Serialize(property.CurrentValue)}"))
                .Order(StringComparer.Ordinal)
                .ToList();
        });

    /// <summary>A check as somebody is allowed to read it.</summary>
    protected static async Task<VerificationDetailResponse> ReadCheckAsync(Person reader, Guid check) =>
        await IdentityApiClient.ReadDataAsync<VerificationDetailResponse>(
            await reader.Client.GetAsync($"{Verifications}/{check}"));

    /// <summary>What a check says it is about, and what proves that, for whoever has to compare the papers with it.</summary>
    protected sealed record Sheet
    {
        public required About Verification { get; init; }

        public string? SubjectDetails { get; init; }

        public string? WhatProvesIt { get; init; }

        public string? MemberName { get; init; }

        public string? MemberNameNow { get; init; }

        public Proof? ProvenBy { get; init; }
    }

    protected sealed record About
    {
        public string? SubjectType { get; init; }

        public Guid? SubjectId { get; init; }

        public string? SubjectName { get; init; }
    }

    /// <summary>The check that stands behind the page whose name is being read.</summary>
    protected sealed record Proof
    {
        public Guid VerificationId { get; init; }

        public string? Type { get; init; }

        public string? Name { get; init; }
    }

    protected static async Task<Sheet> ReadSheetAsync(Person reader, Guid check) =>
        await IdentityApiClient.ReadDataAsync<Sheet>(await reader.Client.GetAsync($"{Verifications}/{check}"));

    /// <summary>
    /// Everything Trust says about somebody on their own profile: their level, their badges, their countries and one row
    /// for each kind of check.
    /// </summary>
    protected async Task<TrustProfileResponse> ProfileAsync(Person person)
    {
        // Confirming a phone number is a check of its own, and a newcomer's has not been delivered yet.
        await Factory.DrainOutboxAsync();

        return await IdentityApiClient.ReadDataAsync<TrustProfileResponse>(
            await person.Client.GetAsync("/api/v1/trust/profile"));
    }

    protected static async Task<string> AccessAsync(Person person) =>
        (await IdentityApiClient.ReadDataAsync<AccessStateResponse>(
            await new IdentityApiClient(person.Client).GetAccessStateAsync())).State;

    /// <summary>
    /// Every change of the account that was announced. The member's notice, their open app and the audit are made
    /// from these. Notices cannot be counted instead, because a second one within the hour is not sent.
    /// </summary>
    protected async Task<List<string>> AnnouncedAsync(Guid member)
    {
        var announced = await Factory.ReadAsync(db => db.Set<OutboxMessage>().AsNoTracking()
            .Where(row => row.EventType.Contains(nameof(UserAccessStateChangedIntegrationEvent))
                && row.Payload.Contains(member.ToString()))
            .OrderBy(row => row.Sequence)
            .Select(row => row.Payload)
            .ToListAsync());

        return
        [
            .. announced
                .Select(payload => JsonSerializer.Deserialize<UserAccessStateChangedIntegrationEvent>(payload, JsonOptions)!)
                .Select(change => $"{change.FromState} to {change.ToState}")
        ];
    }

    protected sealed record Notice(string Title, string Body);

    /// <summary>What the person finds in their inbox about one check.</summary>
    protected static async Task<IReadOnlyList<Notice>> NoticesAsync(Person person, Guid check)
    {
        var answer = await person.Client.GetAsync("/api/v1/notifications?take=50");
        await SucceededAsync(answer);

        using var inbox = JsonDocument.Parse(await answer.Content.ReadAsStringAsync());

        return
        [
            .. inbox.RootElement.GetProperty("data").GetProperty("items").EnumerateArray()
                .Where(item => item.TryGetProperty("entityId", out var about) && about.GetString() == check.ToString())
                .Select(item => new Notice(item.GetProperty("title").GetString()!, item.GetProperty("body").GetString()!))
        ];
    }

    protected static async Task SucceededAsync(HttpResponseMessage response) =>
        response.IsSuccessStatusCode.Should().BeTrue(
            $"the request should succeed, got {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
}
