using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Diaspora.Contracts.Identity.V1.Requests;
using Diaspora.Contracts.Identity.V1.Responses;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;

namespace Diaspora.IntegrationTests.Common;

/// <summary>A member with a client of their own, so that one test can be several people at once.</summary>
public sealed record WaitingTestMember(Guid Id, string Phone, HttpClient Client);

/// <summary>
/// What the tests of the thirty days share (23 Dec 2026): asking for an account to be deleted, signing in again,
/// and looking at the same places before, during and after.
/// <para>
/// A place is a name and a number: how many of the member's things somebody else finds there. It has to be one
/// before they ask, which is what keeps a look that finds nothing from passing for a thing that is hidden.
/// </para>
/// </summary>
public abstract partial class HiddenWhileWaitingTestBase : PooledIdentityTestBase
{
    protected static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    protected HiddenWhileWaitingTestBase(CustomWebApplicationFactory factory) : base(factory) { }

    /// <summary>A member who may contribute, signed in.</summary>
    protected async Task<WaitingTestMember> MemberAsync()
    {
        var (phone, auth) = await RegisterVerifiedMemberAsync();
        var member = new WaitingTestMember(auth.User.Id, phone, Factory.CreateClient());

        Carry(member, auth);

        return member;
    }

    /// <summary>A member of staff with a client of their own.</summary>
    protected async Task<WaitingTestMember> StaffAsync(string role = "Admin")
    {
        var (phone, auth) = await RegisterVerifiedMemberAsync();
        var member = new WaitingTestMember(auth.User.Id, phone, Factory.CreateClient());

        await SeatRoleAsync(member.Id, role);
        await SignInAgainAsync(member);

        return member;
    }

    protected static async Task AskToBeDeletedAsync(WaitingTestMember member) =>
        await DataAsync(await member.Client.PostAsJsonAsync(
            "/api/v1/privacy/deletion", new { currentPassword = ValidPassword, confirmation = "DELETE" }));

    /// <summary>Signing in is all it takes to keep the account.</summary>
    protected static async Task SignInAgainAsync(WaitingTestMember member)
    {
        ArgumentNullException.ThrowIfNull(member);

        var signedIn = await new IdentityApiClient(member.Client).LoginAsync(new LoginRequest
        {
            Email = EmailFor(member.Phone),
            Password = ValidPassword
        });

        Carry(member, await IdentityApiClient.ReadDataAsync<AuthenticationResponse>(signedIn));
    }

    /// <summary>
    /// Everything in these places is there, gone from the moment its owner asks for their account to be deleted,
    /// and back when they sign in.
    /// </summary>
    protected static async Task HiddenWhileWaitingAsync(
        WaitingTestMember owner, IReadOnlyDictionary<string, Func<Task<int>>> places)
    {
        (await OtherThanAsync(places, 1)).Should().BeEmpty("everybody could see it");

        await AskToBeDeletedAsync(owner);
        (await OtherThanAsync(places, 0)).Should().BeEmpty("they were told their account is hidden straight away");

        await SignInAgainAsync(owner);
        (await OtherThanAsync(places, 1)).Should().BeEmpty("signing in takes the deletion back");
    }

    /// <summary>The places with another number in them than the one expected, each with what it has.</summary>
    protected static async Task<List<string>> OtherThanAsync(
        IReadOnlyDictionary<string, Func<Task<int>>> places, int expected)
    {
        ArgumentNullException.ThrowIfNull(places);

        var others = new List<string>();

        foreach (var (name, look) in places)
        {
            var found = await look();

            if (found != expected)
            {
                others.Add($"{name}: {found}");
            }
        }

        return others;
    }

    // ── Looking ──────────────────────────────────────────────────────────────────────────────

    /// <summary>One when a link opens, none when it answers that there is nothing there.</summary>
    protected static Func<Task<int>> Opens(HttpClient reader, string path) => async () =>
    {
        ArgumentNullException.ThrowIfNull(reader);

        var answer = await reader.GetAsync(path);
        answer.StatusCode.Should().BeOneOf([HttpStatusCode.OK, HttpStatusCode.NotFound], path);

        return answer.StatusCode == HttpStatusCode.OK ? 1 : 0;
    };

    /// <summary>One when a page names somebody's thing by its identifier anywhere in it.</summary>
    protected static Func<Task<int>> Lists(HttpClient reader, string path, Guid thing) => async () =>
    {
        ArgumentNullException.ThrowIfNull(reader);

        return Names(await TextAsync(await reader.GetAsync(path)), thing);
    };

    /// <summary>The same for a search that is posted.</summary>
    protected static Func<Task<int>> Finds(HttpClient reader, string path, object search, Guid thing) => async () =>
    {
        ArgumentNullException.ThrowIfNull(reader);

        return Names(await TextAsync(await reader.PostAsJsonAsync(path, search, JsonOptions)), thing);
    };

    /// <summary>One when a page has these words anywhere in it.</summary>
    protected static Func<Task<int>> Says(HttpClient reader, string path, string words) => async () =>
    {
        ArgumentNullException.ThrowIfNull(reader);

        return (await TextAsync(await reader.GetAsync(path))).Contains(words, StringComparison.Ordinal) ? 1 : 0;
    };

    /// <summary>How much a number is above what it was before the thing was there.</summary>
    protected static Func<Task<int>> Above(int before, Func<Task<int>> count) =>
        async () => await count() - before;

    /// <summary>How many things of one kind a country's page says it has.</summary>
    protected static async Task<int> InCountryAsync(HttpClient reader, string country, string kind) =>
        (await GetAsync(reader, $"/api/v1/location/countries/{country}?includeCounts=true"))
        .GetProperty("counts").TryGetProperty(kind, out var count) ? count.GetInt32() : 0;

    /// <summary>
    /// A link to something that is out of sight answers word for word as it does for something that never existed.
    /// </summary>
    /// <param name="path">The route, with <c>{0}</c> where the identifier goes.</param>
    protected static async Task AnswersAsForNothingAsync(HttpClient reader, string path, Guid hidden) =>
        (await AnswerAsync(reader, HttpMethod.Get, path, hidden))
            .Should().Be(
                await AnswerAsync(reader, HttpMethod.Get, path, Guid.NewGuid()),
                "{0} is about nothing",
                WithoutBraces(path));

    /// <summary>So does whatever somebody tries to do with it, such as leaving a comment.</summary>
    protected static async Task RefusesAsForNothingAsync(
        HttpClient reader, HttpMethod method, string path, Guid hidden, object body)
    {
        var refusal = await AnswerAsync(reader, method, path, hidden, body);

        refusal.Should().StartWith("404 ", "{0} is about nothing", WithoutBraces(path));
        refusal.Should().Be(
            await AnswerAsync(reader, method, path, Guid.NewGuid(), body),
            "{0} is about nothing",
            WithoutBraces(path));
    }

    /// <summary>A brace in the reason for a check makes the message of its failure unreadable.</summary>
    private static string WithoutBraces(string path) => path.Replace("{0}", "(id)", StringComparison.Ordinal);

    /// <summary>The code somebody is refused with.</summary>
    protected static async Task<string?> RefusalAsync(WaitingTestMember member, string path, object body)
    {
        ArgumentNullException.ThrowIfNull(member);

        var answer = await member.Client.PostAsJsonAsync(path, body, JsonOptions);
        var said = await answer.Content.ReadAsStringAsync();
        answer.IsSuccessStatusCode.Should().BeFalse("{0} answered {1}", path, said);

        return JsonNode.Parse(said)!["code"]?.GetValue<string>();
    }

    /// <summary>What a route answers, apart from what differs between any two requests.</summary>
    private static async Task<string> AnswerAsync(
        HttpClient reader, HttpMethod method, string path, Guid id, object? body = null)
    {
        ArgumentNullException.ThrowIfNull(reader);

        using var request = new HttpRequestMessage(method, path.Replace("{0}", id.ToString(), StringComparison.Ordinal))
        {
            Content = body is null ? null : JsonContent.Create(body, options: JsonOptions)
        };

        var answer = await reader.SendAsync(request);
        var said = JsonNode.Parse(await answer.Content.ReadAsStringAsync())!.AsObject();

        foreach (var own in (string[])["traceId", "correlationId", "timestamp", "instance", "meta"])
        {
            said.Remove(own);
        }

        return $"{(int)answer.StatusCode} {said.ToJsonString()}"
            .Replace(id.ToString(), "(id)", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>What one module answers another, asked the way a request of its own would.</summary>
    protected async Task<T> AskAsync<TService, T>(Func<TService, Task<T>> ask)
        where TService : notnull
    {
        ArgumentNullException.ThrowIfNull(ask);

        using var scope = Factory.Services.CreateScope();

        return await ask(scope.ServiceProvider.GetRequiredService<TService>());
    }

    // ── Plumbing ─────────────────────────────────────────────────────────────────────────────

    protected static async Task<JsonElement> PostAsync(WaitingTestMember member, string path, object? body = null)
    {
        ArgumentNullException.ThrowIfNull(member);

        return await DataAsync(await member.Client.PostAsJsonAsync(path, body ?? new { }, JsonOptions));
    }

    protected static async Task<JsonElement> GetAsync(HttpClient reader, string path)
    {
        ArgumentNullException.ThrowIfNull(reader);

        return await DataAsync(await reader.GetAsync(path));
    }

    /// <summary>The address a page gives itself.</summary>
    protected static async Task<string> SlugAsync(HttpClient reader, string path) =>
        (await GetAsync(reader, path)).GetProperty("slug").GetString()!;

    protected static async Task<JsonElement> DataAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await TextAsync(response));

        return document.RootElement.GetProperty("data").Clone();
    }

    private static async Task<string> TextAsync(HttpResponseMessage response)
    {
        ArgumentNullException.ThrowIfNull(response);

        var body = await response.Content.ReadAsStringAsync();
        response.IsSuccessStatusCode.Should().BeTrue($"{response.RequestMessage?.RequestUri} answered {body}");

        return body;
    }

    private static int Names(string page, Guid thing) =>
        page.Contains(thing.ToString(), StringComparison.OrdinalIgnoreCase) ? 1 : 0;

    private static void Carry(WaitingTestMember member, AuthenticationResponse auth) =>
        member.Client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", auth.Tokens.AccessToken);
}
