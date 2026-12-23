using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.Contracts.Providers.V1;
using Diaspora.Domain.Abstractions;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Providers.Application.Verification;
using Diaspora.Modules.Providers.Contracts.V1.Requests;
using Diaspora.Modules.Providers.Contracts.V1.Responses;
using Diaspora.Modules.Providers.Domain.Enums;
using Diaspora.Modules.Providers.Domain.Identifiers;
using Diaspora.Modules.Providers.Domain.Providers;
using Diaspora.Persistence;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// What a business page says about the business's checks, and to whom — 22 Dec 2026.
/// <para>
/// A check that was refused, is still being decided or was taken back is between the business and the safety
/// team. The page used to send every one of them, with the reason, to any signed-in reader. A reader is told
/// what has been proven. The people who run the business are told about every check, in the sentence the
/// reviewer wrote for them, and only staff read the code the reviewer filed it under.
/// </para>
/// </summary>
[Collection(AssortedCollection.Name)]
public sealed class ProviderVerificationDisclosureTests : PooledIdentityTestBase
{
    private const string Root = "/api/v1/providers";
    private const string Code = "SUSPECTED_FRAUD";
    private const string Sentence = "The registration certificate has been altered.";
    private const string Withdrawn = "The society has struck this branch off.";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public ProviderVerificationDisclosureTests(CustomWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task A_refused_check_is_told_to_the_business_and_to_no_other_reader()
    {
        var owner = await PersonAsync();
        var stranger = await PersonAsync();
        var business = await RegisterAsync(owner);

        await DecideAsync(await SubmitAsync(owner, business), "Reject");

        // The business is told, so the silence below is a choice and not a refusal that never arrived.
        var (page, _) = await ReadAsync(owner, $"{Root}/{business.Value}");
        page.Verification.Status.Should().Be("Rejected");
        page.Verification.Claims.Should().ContainSingle(claim => claim.State == "Rejected" && claim.Reason == Sentence);

        foreach (var path in new[] { $"{Root}/{business.Value}", $"{Root}/slug/{page.Slug}" })
        {
            var (seen, body) = await ReadAsync(stranger, path);

            body.Should().NotContain(Code).And.NotContain(Sentence).And.NotContain("Rejected");
            seen.Verification.Should().BeEquivalentTo(NothingProven);
        }

        var listed = await BodyAsync(await stranger.Client.GetAsync($"{Root}?query={Uri.EscapeDataString(page.Name)}"));
        listed.Should().Contain(business.Value.ToString(), "the business is still in the directory");
        listed.Should().NotContain(Code).And.NotContain(Sentence).And.NotContain("Rejected");
    }

    /// <summary>It is an answer, so the business stops waiting and reads what is missing. It is no badge.</summary>
    [Fact]
    public async Task Part_of_a_check_gives_the_business_no_badge_until_the_rest_is_approved()
    {
        var owner = await PersonAsync();
        var stranger = await PersonAsync();
        var business = await RegisterAsync(owner);
        var path = $"{Root}/{business.Value}";

        var check = await SubmitAsync(owner, business);
        await DecideAsync(check, "PartiallyApprove");

        var (page, _) = await ReadAsync(owner, path);
        page.Verification.Status.Should().Be("Unverified");
        page.Verification.Claims.Should().ContainSingle(claim => claim.State == "Unverified" && claim.Reason == Sentence);
        (await ReadAsync(stranger, path)).Page.Verification.Should().BeEquivalentTo(NothingProven);

        await DecideAsync(check, "Approve");

        (await ReadAsync(stranger, path)).Page.Verification.VerifiedKinds.Should().Equal("Business");
    }

    [Fact]
    public async Task A_reader_sees_what_is_proven_and_the_people_who_run_it_see_every_check()
    {
        var owner = await PersonAsync();
        var editor = await PersonAsync();
        var contributor = await PersonAsync();
        var stranger = await PersonAsync();
        var business = await RegisterAsync(owner);
        var path = $"{Root}/{business.Value}";

        await SeedChecksAsync(business, owner, editor, contributor);

        var (staffId, signedIn) = await SignInAsRoleAsync("Moderator");
        var staff = Signed(staffId, signedIn.Tokens.AccessToken);

        // Everybody is shown the same badge.
        var (page, _) = await ReadAsync(owner, path);
        page.Verification.IsVerified.Should().BeTrue();
        page.Verification.Status.Should().Be("Verified");
        page.Verification.VerifiedKinds.Should().BeEquivalentTo("Identity", "Certification");
        page.Verification.VerifiedAt.Should().NotBeNull();
        page.Verification.ExpiresAt.Should().NotBeNull();

        // Somebody who helps with it, but may not edit it, is one more reader.
        foreach (var reader in new[] { stranger, contributor })
        {
            var (seen, body) = await ReadAsync(reader, path);

            body.Should().NotContain(Code).And.NotContain(Sentence).And.NotContain(Withdrawn);
            body.Should().NotContain("Rejected").And.NotContain("Pending").And.NotContain("Revoked").And.NotContain("Expired");
            seen.Verification.Should().BeEquivalentTo(page.Verification with { Claims = [] });
            seen.Certifications.Select(Describe).Should().BeEquivalentTo(
                [("Food hygiene", "Claimed", false, false), ("Gas Safe", "Verified", true, false)]);
        }

        foreach (var reader in new[] { owner, editor, staff })
        {
            var (seen, _) = await ReadAsync(reader, path);
            var code = reader == staff ? Code : null;

            seen.Verification.Claims.Select(claim => (claim.Kind, claim.State, claim.Reason, claim.ReasonCode))
                .Should().BeEquivalentTo(new (string, string, string?, string?)[]
                {
                    ("Identity", "Verified", null, null),
                    ("Business", "Rejected", Sentence, code),
                    ("Professional", "Pending", null, null),
                    ("Organization", "Revoked", Withdrawn, null),
                    ("Document", "Expired", null, null),
                    ("Certification", "Rejected", Sentence, code),
                    ("Certification", "Verified", null, null)
                });
            seen.Certifications.Select(Describe).Should().BeEquivalentTo(
                [("Food hygiene", "Rejected", false, true), ("Gas Safe", "Verified", true, true)]);
        }
    }

    // ── Reading ──────────────────────────────────────────────────────────────────────────────

    private static (string Name, string Status, bool IsVerified, bool HasScan) Describe(ProviderCertificationResponse licence) =>
        (licence.Name, licence.Status, licence.IsVerified, licence.EvidenceMediaId is not null);

    /// <summary>What a reader is told of a business with nothing proven, whatever it has tried.</summary>
    private static readonly ProviderVerificationResponse NothingProven = new()
    {
        IsVerified = false,
        Status = "Unverified",
        VerifiedKinds = [],
        VerifiedAt = null,
        ExpiresAt = null,
        Claims = []
    };

    /// <summary>The page twice over: as the contract types it, and as the bytes that were sent.</summary>
    private static async Task<(ProviderResponse Page, string Body)> ReadAsync(Person reader, string path)
    {
        var response = await reader.Client.GetAsync(path);

        return (await IdentityApiClient.ReadDataAsync<ProviderResponse>(response), await BodyAsync(response));
    }

    private static async Task<string> BodyAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.IsSuccessStatusCode.Should().BeTrue($"the request should succeed, got {(int)response.StatusCode}: {body}");

        return body;
    }

    // ── Seeding ──────────────────────────────────────────────────────────────────────────────

    private sealed record Person(UserId Id, HttpClient Client, string Token);

    private async Task<Person> PersonAsync()
    {
        var (_, auth) = await RegisterVerifiedMemberAsync();

        return Signed(auth.User.Id, auth.Tokens.AccessToken);
    }

    private Person Signed(Guid id, string token)
    {
        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        return new Person(UserId.From(id), client, token);
    }

    private static async Task<ProviderId> RegisterAsync(Person owner)
    {
        var registered = await IdentityApiClient.ReadDataAsync<ProviderResponse>(
            await owner.Client.PostAsJsonAsync(Root, new
            {
                name = $"Akwaaba Remittance {Guid.NewGuid():N}",
                providerType = "Business",
                category = "Restaurants",
                description = "Money home the same day.",
                cityName = "London",
                countryCode = "GB",
                phone = "+447700900456"
            }, JsonOptions));

        await BodyAsync(await owner.Client.PutAsJsonAsync(
            $"{Root}/{registered.ProviderId}/status", new { status = "Active" }, JsonOptions));

        return ProviderId.From(registered.ProviderId);
    }

    /// <summary>One check in every state a check can be in, on the business and on two of its licences.</summary>
    private async Task SeedChecksAsync(ProviderId business, Person owner, Person editor, Person contributor)
    {
        using var scope = Factory.Services.CreateScope();
        var provider = await scope.ServiceProvider.GetRequiredService<DiasporaDbContext>()
            .Set<Provider>().AsSplitQuery().SingleAsync(row => row.Id == business);
        var now = DateTimeOffset.UtcNow;

        AddToTeam(editor, ProviderRole.Editor);
        AddToTeam(contributor, ProviderRole.Contributor);

        Check(ProviderVerificationKind.Identity, ProviderVerificationState.Verified);
        Check(ProviderVerificationKind.Business, ProviderVerificationState.Rejected, Sentence);
        Check(ProviderVerificationKind.Professional, ProviderVerificationState.Pending);
        Check(ProviderVerificationKind.Organization, ProviderVerificationState.Revoked, Withdrawn);
        Check(ProviderVerificationKind.Document, ProviderVerificationState.Expired);
        Check(ProviderVerificationKind.Certification, ProviderVerificationState.Rejected, Sentence, AddLicence("Food hygiene"));
        Check(ProviderVerificationKind.Certification, ProviderVerificationState.Verified, licence: AddLicence("Gas Safe"));

        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();

        void AddToTeam(Person person, ProviderRole role) =>
            provider.AddMember(ProviderMembershipId.New(), person.Id, role, now, owner.Id).IsSuccess.Should().BeTrue();

        ProviderCertificationId AddLicence(string name)
        {
            var id = ProviderCertificationId.New();
            provider.AddCertification(ProviderCertification.Create(
                id, name, "The issuing body", evidenceMediaId: MediaId.From(Guid.NewGuid())).Value).IsSuccess.Should().BeTrue();

            return id;
        }

        void Check(
            ProviderVerificationKind kind, ProviderVerificationState state, string? reason = null, ProviderCertificationId? licence = null)
        {
            var trustId = Guid.NewGuid();
            provider.SubmitVerification(kind, ProviderVerificationId.New(), trustId, owner.Id, now, licence).IsSuccess.Should().BeTrue();

            if (state != ProviderVerificationState.Pending)
            {
                provider.ApplyVerificationOutcome(
                    kind, state, now, now.AddDays(60), Code, reason, trustId).IsSuccess.Should().BeTrue();
            }
        }
    }

    /// <summary>
    /// Opens the case Trust decides. Through the command, because no route raises a business's claim yet.
    /// </summary>
    private async Task<Guid> SubmitAsync(Person owner, ProviderId business)
    {
        using var scope = Factory.Services.CreateScope();
        ScopedCurrentUser.Apply(scope.ServiceProvider, owner.Token);

        var accepted = await scope.ServiceProvider.GetRequiredService<ISender>().Send(new SubmitProviderVerificationCommand
        {
            ProviderId = business.Value,
            Request = new SubmitProviderVerificationRequest
            {
                Kind = "Business",
                EvidenceMediaIds = [await owner.Client.UploadIdentityPhotoAsync()]
            }
        });

        accepted.IsSuccess.Should().BeTrue(accepted.IsFailure ? accepted.Error.Code : null);

        return accepted.Value.TrustVerificationId;
    }

    /// <summary>Decides it the way a reviewer does, and lets the decision travel back to the business.</summary>
    private async Task DecideAsync(Guid trustVerificationId, string decision)
    {
        await SignInAsRoleAsync("Moderator");

        await BodyAsync(await HttpClient.PostAsJsonAsync(
            $"/api/v1/trust/verifications/{trustVerificationId}/review",
            new { decision, rejectionReason = Code, details = Sentence }));

        await Factory.DrainOutboxAsync();
    }
}
