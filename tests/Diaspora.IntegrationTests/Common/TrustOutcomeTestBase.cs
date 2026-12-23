using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.Contracts.Trust.V1.Events;
using Diaspora.Domain.Abstractions;
using Diaspora.Modules.Trust.Domain;
using Diaspora.Persistence;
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
    private const string Verifications = "/api/v1/trust/verifications";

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
        new { evidenceMediaIds = new[] { await person.Client.UploadIdentityPhotoAsync() } };

    /// <summary>Decides a case the way a reviewer does, and lets the decision travel to whoever asked.</summary>
    protected async Task DecideAsync(Guid verificationId, object decision)
    {
        _reviewer ??= await StaffAsync();

        await SucceededAsync(await _reviewer.Client.PostAsJsonAsync(
            $"{Verifications}/{verificationId}/review", decision, JsonOptions));

        await Factory.DrainOutboxAsync();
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

    protected static async Task SucceededAsync(HttpResponseMessage response) =>
        response.IsSuccessStatusCode.Should().BeTrue(
            $"the request should succeed, got {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
}
