using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.Domain.Abstractions;
using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.Modules.CommunityLife.Domain.Organizations;
using Diaspora.Persistence;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Diaspora.IntegrationTests.Common;

/// <summary>An organization that goes away and comes back, for the tests of what people can do in it meanwhile.</summary>
public abstract class OrganizationAwayTestBase : PooledIdentityTestBase
{
    protected const string Organizations = "/api/v1/community-life/organizations";

    protected OrganizationAwayTestBase(CustomWebApplicationFactory factory) : base(factory) { }

    /// <summary>Takes it away, and answers how it comes back.</summary>
    protected async Task<Func<Task>> TakeAwayAsync(HttpClient owner, Guid organization, string how)
    {
        var page = $"{Organizations}/{organization}";

        switch (how)
        {
            case "archived":
                await DataAsync(await owner.PostAsJsonAsync($"{page}/archive", new { }));

                return async () => await DataAsync(await owner.PostAsJsonAsync($"{page}/restore", new { }));

            case "deleted":
                await DataAsync(await owner.DeleteAsync(page));

                return async () => await DataAsync(await owner.PostAsJsonAsync($"{page}/restore", new { }));

            default:
                var moderator = UserId.New();
                await DecideAsync(organization, found =>
                {
                    if (how == "hidden")
                    {
                        found.Hide("Is this real?", moderator, DateTimeOffset.UtcNow);
                    }
                    else
                    {
                        found.Suspend("Asks for fees.", moderator, DateTimeOffset.UtcNow);
                    }
                });

                return () => DecideAsync(organization, found => found.Clear(moderator, DateTimeOffset.UtcNow));
        }
    }

    private async Task DecideAsync(Guid organization, Action<Organization> decide)
    {
        using var scope = Factory.Services.CreateScope();
        var id = OrganizationId.From(organization);

        decide(await scope.ServiceProvider.GetRequiredService<DiasporaDbContext>()
            .Set<Organization>().SingleAsync(found => found.Id == id));

        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
    }

    protected static async Task<Guid> OrganizationAsync(HttpClient owner, bool publish = true)
    {
        var organization = (await DataAsync(await owner.PostAsJsonAsync(Organizations, new
        {
            name = $"Association of Helpers {Guid.NewGuid():N}",
            summary = "People who help each other.",
            organizationTypeKey = "cultural-association",
            countryCode = "GB",
            cityName = "London",
            membershipPolicy = "Open"
        }))).GetProperty("organizationId").GetGuid();

        if (publish)
        {
            await DataAsync(await owner.PostAsJsonAsync($"{Organizations}/{organization}/publish", new { }));
        }

        return organization;
    }

    protected async Task<HttpClient> PersonAsync()
    {
        var (_, auth) = await RegisterVerifiedMemberAsync();

        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", auth.Tokens.AccessToken);

        return client;
    }

    protected static async Task ShouldBeRefusedAsync(HttpResponseMessage response, string code)
    {
        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.Conflict, body);
        using var document = JsonDocument.Parse(body);
        document.RootElement.GetProperty("code").GetString().Should().Be(code);
    }

    protected static async Task<JsonElement> DataAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.IsSuccessStatusCode.Should().BeTrue("the body says why it was not: {0}", body);

        if (body.Length == 0)
        {
            return default;
        }

        using var document = JsonDocument.Parse(body);

        return document.RootElement.TryGetProperty("data", out var data) ? data.Clone() : default;
    }
}
