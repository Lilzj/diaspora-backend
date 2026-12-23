using System.Net;
using System.Net.Http.Json;
using Diaspora.Contracts.Identity.V1.Requests;
using Diaspora.Contracts.Identity.V1.Responses;
using Diaspora.Domain.Identity.Agreements;
using Diaspora.Domain.Identity.Users;
using Diaspora.Domain.Identity.Verification;
using Diaspora.Infrastructure.Identity.Hosting;
using Diaspora.IntegrationTests.Common;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Diaspora.IntegrationTests.Identity;

/// <summary>
/// What members agreed to, on PostgreSQL (23 Dec 2026): the table as the migration makes it, presses that really
/// are at once, and Identity's own erasure, none of which SQLite has. Skipped unless
/// <see cref="PostgresTestDatabase"/> names a migrated, disposable database.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class MemberAgreementPostgresTests : IdentityTestBase<PostgresWebApplicationFactory>
{
    private const string Agreements = "/api/v1/privacy/agreements";

    public MemberAgreementPostgresTests(PostgresWebApplicationFactory factory) : base(factory) { }

    [PostgresFact]
    public async Task Presses_at_the_same_moment_are_one_record_and_every_one_is_answered()
    {
        var terms = (await CurrentAsync()).Single(text => text.Document == MemberAgreement.Documents.Terms);
        var member = await SignUpAsync();

        var presses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => HttpClient.PostAsJsonAsync(
            Agreements, new AgreeToLegalDocumentRequest { Document = terms.Document, Version = terms.Version })));

        presses.Select(press => press.StatusCode).Should().OnlyContain(status => status == HttpStatusCode.OK);
        (await RecordsOfAsync(member)).Should().Equal($"terms {terms.Version} sign-in");
    }

    [PostgresFact]
    public async Task A_deletion_keeps_the_record_and_says_for_how_long()
    {
        var shown = await CurrentAsync();
        var member = await SignUpAsync(shown);
        string[] agreed = [.. shown.Select(text => $"{text.Document} {text.Version} sign-up").Order(StringComparer.Ordinal)];

        (await RecordsOfAsync(member)).Should().Equal(agreed);

        var preview = await Factory.PreviewModuleAsync("Identity", member);
        var kept = preview.Single(line => line.DataSet == "what you agreed to");
        (kept.Outcome, kept.RecordsAffected, kept.Reason).Should().Be(
            (ErasureOutcome.Retained, 2, "Kept for 12 months for complaints and legal claims, then deleted."));

        using var asked = await HttpClient.PostAsJsonAsync(
            "/api/v1/privacy/deletion", new { currentPassword = ValidPassword, confirmation = "DELETE" });
        asked.StatusCode.Should().Be(HttpStatusCode.OK, await asked.Content.ReadAsStringAsync());

        await LetTheWaitEndAsync(member);

        (await Factory.ReadAsync(db => db.Set<User>().IgnoreQueryFilters().AsNoTracking()
                .SingleAsync(user => user.Id == UserId.From(member))))
            .FullName.Value.Should().Be("Deleted member", "the erasure ran, so what is left is what it kept");
        (await RecordsOfAsync(member)).Should().Equal(agreed);

        // A run that is repeated finds the same rows and says the same about them.
        (await Factory.EraseModuleAsync("Identity", member)).Should().ContainEquivalentOf(kept);
    }

    // ── Steps ───────────────────────────────────────────────────────────────────────────────

    private async Task<List<LegalDocumentSummaryResponse>> CurrentAsync() =>
        await IdentityApiClient.ReadDataAsync<List<LegalDocumentSummaryResponse>>(
            await HttpClient.GetAsync("/api/v1/legal/documents"));

    private async Task<Guid> SignUpAsync(IEnumerable<LegalDocumentSummaryResponse>? shown = null)
    {
        var phone = NextPhoneNumber();

        await IdentityApiClient.ReadDataAsync<RegistrationResponse>(await Api.RegisterAsync(
            RegistrationFor(phone) with
            {
                AgreedTo = shown is null
                    ? null
                    : [.. shown.Select(text => new AgreedLegalDocument { Document = text.Document, Version = text.Version })]
            }));

        var auth = await IdentityApiClient.ReadDataAsync<AuthenticationResponse>(
            await Api.VerifyPhoneAsync(new VerifyPhoneRequest
            {
                PhoneNumber = phone,
                Code = Factory.OtpCodes.LatestFor(phone, OtpPurpose.PhoneVerification),
                Platform = "Android",
                AppVersion = "1.0.0"
            }));

        Api.Authenticate(auth.Tokens.AccessToken);

        return auth.User.Id;
    }

    private Task<List<string>> RecordsOfAsync(Guid member) =>
        Factory.ReadAsync(async db => (await db.Set<MemberAgreement>().AsNoTracking()
                .Where(record => record.UserId == UserId.From(member))
                .ToListAsync())
            .Select(record => $"{record.Document} {record.Version} {record.Place}")
            .Order(StringComparer.Ordinal)
            .ToList());

    private async Task LetTheWaitEndAsync(Guid member)
    {
        using (var scope = Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<Persistence.DiasporaDbContext>();
            var user = await db.Set<User>().FirstAsync(candidate => candidate.Id == UserId.From(member));

            db.Entry(user).Property(nameof(User.DeletionScheduledFor)).CurrentValue = DateTimeOffset.UtcNow.AddMinutes(-1);
            await db.SaveChangesAsync();
        }

        await Factory.Services.GetServices<IHostedService>().OfType<AccountErasureSweep>().Single().RunOnceAsync();
    }
}
