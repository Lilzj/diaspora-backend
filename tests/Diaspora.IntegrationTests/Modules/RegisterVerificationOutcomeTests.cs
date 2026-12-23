using System.Net;
using System.Net.Http.Json;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Trust.Domain;
using Diaspora.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// The check on an issuing authority or an embassy, from the question to the badge — 23 Dec 2026.
/// <para>
/// Both records hold a badge and the number of the last case, and no word for "waiting". A case without a badge used
/// to be read as waiting, so any answer but a full yes was the last one there could be.
/// </para>
/// </summary>
[Collection(AssortedCollection.Name)]
public sealed class RegisterVerificationOutcomeTests : TrustOutcomeTestBase
{
    private const string Root = "/api/v1/intelligence";

    public RegisterVerificationOutcomeTests(CustomWebApplicationFactory factory) : base(factory) { }

    [Theory]
    [InlineData("authorities")]
    [InlineData("embassies")]
    public async Task Part_of_a_check_gives_no_badge_and_it_can_be_asked_about_again(string register)
    {
        var editor = await StaffAsync("Admin");
        var entry = await AddAsync(editor, register);

        var first = await AskAboutAsync(editor, entry);
        (await AskAsync(editor, entry)).StatusCode.Should().Be(HttpStatusCode.Conflict, "the first is still open");

        await DecideAsync(first, ApproveInPart);
        (await IsVerifiedAsync(editor, entry)).Should().BeFalse();

        var second = await AskAboutAsync(editor, entry);
        second.Should().NotBe(first, "nobody looks at a case again once it has its answer");

        await DecideAsync(second, Approve);
        (await IsVerifiedAsync(editor, entry)).Should().BeTrue();
    }

    [Theory]
    [InlineData("authorities")]
    [InlineData("embassies")]
    public async Task Part_of_a_later_check_leaves_the_badge_an_earlier_one_gave(string register)
    {
        var editor = await StaffAsync("Admin");
        var entry = await AddAsync(editor, register);
        await DecideAsync(await AskAboutAsync(editor, entry), Approve);

        var later = await AskAboutAsync(editor, entry);
        await DecideAsync(later, ApproveInPart);
        (await IsVerifiedAsync(editor, entry)).Should().BeTrue();

        await DecideAsync(later, Withdraw);
        (await IsVerifiedAsync(editor, entry)).Should().BeTrue("the check that gave it still stands");
    }

    [Theory]
    [InlineData("authorities")]
    [InlineData("embassies")]
    public async Task What_a_reviewer_asks_for_is_sent_by_asking_again(string register)
    {
        var editor = await StaffAsync("Admin");
        var entry = await AddAsync(editor, register);
        var asked = await AskAboutAsync(editor, entry);

        await SendWhatWasAskedForAsync(editor, asked, document => AskAsync(editor, entry, document));
        await DecideAsync(asked, Approve);

        (await IsVerifiedAsync(editor, entry)).Should().BeTrue();
    }

    // ── Seeding and reading ──────────────────────────────────────────────────────────────────

    private sealed record Entry(string Register, Guid Id)
    {
        public string Path => $"{Root}/{Register}/{Id}";
    }

    /// <summary>What both kinds of record answer with. Each names its own id.</summary>
    private sealed record Registered
    {
        public Guid? IssuingAuthorityId { get; init; }

        public Guid? EmbassyId { get; init; }

        public bool IsVerified { get; init; }
    }

    private static async Task<Entry> AddAsync(Person editor, string register)
    {
        var added = await IdentityApiClient.ReadDataAsync<Registered>(await editor.Client.PostAsJsonAsync(
            $"{Root}/{register}",
            new
            {
                countryCode = "MU",
                servesCountryCode = "NG",
                name = $"Passport and Immigration Office {Guid.NewGuid():N}",
                authorityType = "ImmigrationDepartment"
            },
            JsonOptions));

        return new Entry(register, (added.IssuingAuthorityId ?? added.EmbassyId)!.Value);
    }

    private static async Task<HttpResponseMessage> AskAsync(Person editor, Entry entry, Guid? document = null) =>
        await editor.Client.PostAsJsonAsync(
            $"{entry.Path}/verification",
            new { evidence = new[] { new { mediaId = document ?? await editor.Client.UploadIdentityPhotoAsync() } } },
            JsonOptions);

    /// <summary>Asks, and gives the case a reviewer then holds. The route answers with the record alone.</summary>
    private async Task<Guid> AskAboutAsync(Person editor, Entry entry)
    {
        await SucceededAsync(await AskAsync(editor, entry));

        using var scope = Factory.Services.CreateScope();

        var cases = await scope.ServiceProvider.GetRequiredService<DiasporaDbContext>()
            .Set<VerificationRequest>()
            .AsNoTracking()
            .Where(request => request.SubjectId == entry.Id)
            .ToListAsync();

        return cases.MaxBy(request => request.SubmittedAt)!.Id.Value;
    }

    private static async Task<bool> IsVerifiedAsync(Person editor, Entry entry) =>
        (await IdentityApiClient.ReadDataAsync<Registered>(await editor.Client.GetAsync(entry.Path))).IsVerified;
}
