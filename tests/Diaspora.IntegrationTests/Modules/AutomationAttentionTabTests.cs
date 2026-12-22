using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.Domain.Abstractions;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Automation.Domain.Automations;
using Diaspora.Modules.Automation.Domain.Identifiers;
using Diaspora.Modules.Automation.Domain.Repositories;
using Diaspora.Modules.Creator.Domain.Creators;
using Diaspora.Modules.Creator.Domain.Enums;
using Diaspora.Modules.Creator.Domain.Identifiers;
using Diaspora.Modules.Creator.Domain.Repositories;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// The app's "Needs attention" tab holds what the platform stopped — 22 Dec 2026.
/// <para>
/// It was read as the state of that name, and nothing sets that state: the platform switches off what it
/// stops. So somebody whose automation had been switched off opened the tab and was told that none of
/// theirs were in it. Each half was right on its own, which is why the first test goes through the
/// engine and does not set the state itself.
/// </para>
/// </summary>
[Collection(PlatformCollection.Name)]
public sealed class AutomationAttentionTabTests : PooledIdentityTestBase
{
    private const string Automations = "/api/v1/automations";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public AutomationAttentionTabTests(CustomWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task One_the_platform_switched_off_is_in_the_tab_until_somebody_turns_it_on()
    {
        var creator = await PersonAsync();
        await WithCreatorAsync(creator, profile => profile.ApplyStatus(
            CreatorStatus.Contributor, CreatorStatus.Contributor, DateTimeOffset.UtcNow));

        var automation = await CreateAsync(creator, "Weekly numbers", ownerKind: "creator");
        var tab = $"ownerKind=creator&ownerId={creator.Id}&status=attention";

        (await ListAsync(creator, tab)).Items.Should().BeEmpty("it is running");

        await SuspendAsync(creator, suspended: true);
        (await creator.Client.PostAsJsonAsync(
                $"{Automations}/{automation}/run", new { reason = "manual" }, JsonOptions))
            .EnsureSuccessStatusCode();
        await SuspendAsync(creator, suspended: false);

        var stopped = (await ListAsync(creator, tab)).Items.Should().ContainSingle().Subject;
        stopped.Id.Should().Be(automation);
        stopped.Status.Should().Be("DISABLED", "the platform switches off what it stops");
        stopped.AttentionReason.Should().NotBeNullOrWhiteSpace("the tab goes by the reason");

        await SetStatusAsync(creator, automation, "ACTIVE");

        (await ListAsync(creator, tab)).Items.Should().BeEmpty("somebody has dealt with it");
    }

    [Fact]
    public async Task The_tab_holds_what_the_platform_stopped_and_nothing_else_across_its_pages()
    {
        var member = await PersonAsync();

        // Each of these is as its owner left it, or did what it was asked.
        await CreateAsync(member, "Draft", status: "DRAFT");
        await CreateAsync(member, "Running");
        await SetStatusAsync(member, await CreateAsync(member, "Paused by its owner"), "PAUSED");
        await SetStatusAsync(member, await CreateAsync(member, "Switched off by its owner"), "DISABLED");
        await ChangeAsync(await CreateAsync(member, "Finished"), automation =>
            automation.Expire("This automation reached the end date you set.", DateTimeOffset.UtcNow));

        // Each of these the platform stopped, and nobody has turned on since.
        await ChangeAsync(await CreateAsync(member, "Switched off"), Stop);

        var pausedSince = await CreateAsync(member, "Switched off, and paused since");
        await ChangeAsync(pausedSince, Stop);
        await SetStatusAsync(member, pausedSince, "PAUSED");

        await ChangeAsync(await CreateAsync(member, "Flagged, and not switched off"), automation =>
            automation.FlagForAttention("Something it needs has gone.", disable: false, DateTimeOffset.UtcNow));

        // And this one it left on, because only one step of it stopped.
        await ChangeAsync(await CreateAsync(member, "On, and refused a step"), automation =>
            automation.NoteRefusal("Your followers were not messaged.", DateTimeOffset.UtcNow));

        var first = await ListAsync(member, "status=attention&limit=2");
        first.Items.Select(row => row.Name).Should().Equal(
            "On, and refused a step", "Flagged, and not switched off");

        var second = await ListAsync(
            member, $"status=attention&limit=2&cursor={Uri.EscapeDataString(first.NextCursor!)}");
        second.Items.Select(row => row.Name).Should().Equal("Switched off, and paused since", "Switched off");
        second.NextCursor.Should().BeNull("that was the last page");

        // A state is still a state, whoever put the automation in it.
        (await ListAsync(member, "status=disabled")).Items.Select(row => row.Name).Should().Equal(
            "Switched off", "Switched off by its owner");
    }

    private static void Stop(AutomationDefinition automation) =>
        automation.FlagForAttention(
            "Whoever turned this on no longer has permission to run it.", disable: true, DateTimeOffset.UtcNow);

    // ── The people ──────────────────────────────────────────────────────────────────────────

    private sealed record Person(HttpClient Client, Guid Id);

    private async Task<Person> PersonAsync()
    {
        var (_, auth) = await RegisterVerifiedMemberAsync();

        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", auth.Tokens.AccessToken);

        return new Person(client, auth.User.Id);
    }

    private Task SuspendAsync(Person member, bool suspended) =>
        WithCreatorAsync(member, profile => profile.ApplyStanding(
            isRestricted: false, suspended, suspended ? "Under review" : null, DateTimeOffset.UtcNow));

    private async Task WithCreatorAsync(Person member, Action<CreatorProfile> change)
    {
        using var scope = Factory.Services.CreateScope();
        var creators = scope.ServiceProvider.GetRequiredService<ICreatorProfileRepository>();
        var creator = await creators.FindByUserAsync(member.Id);

        if (creator is null)
        {
            creator = CreatorProfile.Open(CreatorId.New(), member.Id, "Amara Okafor", "NG", DateTimeOffset.UtcNow);
            creators.Add(creator);
        }

        change(creator);

        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
    }

    // ── Their automations ───────────────────────────────────────────────────────────────────

    private sealed record Page(IReadOnlyList<Row> Items, string? NextCursor);

    private sealed record Row(Guid Id, string Name, string Status, string? AttentionReason);

    private static async Task<Guid> CreateAsync(
        Person person, string name, string ownerKind = "user", string status = "ACTIVE") =>
        (await ReadAsync<Row>(await person.Client.PostAsJsonAsync(Automations, new
        {
            name,
            scope = new { ownerKind, ownerId = person.Id },
            trigger = new { key = "manual.run" },
            conditions = Array.Empty<object>(),
            actions = new[] { new { key = "notify.self" } },
            status,
            idempotencyKey = Guid.NewGuid().ToString("N")
        }, JsonOptions))).Id;

    private static async Task SetStatusAsync(Person person, Guid automation, string status) =>
        (await person.Client.PatchAsJsonAsync($"{Automations}/{automation}/status", new { status }, JsonOptions))
        .EnsureSuccessStatusCode();

    private static async Task<Page> ListAsync(Person person, string query) =>
        await ReadAsync<Page>(await person.Client.GetAsync($"{Automations}?{query}"));

    /// <summary>What the platform does to one, which no request can ask for.</summary>
    private async Task ChangeAsync(Guid automation, Action<AutomationDefinition> change)
    {
        using var scope = Factory.Services.CreateScope();
        var automations = scope.ServiceProvider.GetRequiredService<IAutomationRepository>();

        change((await automations.GetWithAuditAsync(AutomationId.From(automation)))!);

        await automations.SaveChangesAsync();
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.IsSuccessStatusCode.Should().BeTrue(body);

        using var document = JsonDocument.Parse(body);

        return document.RootElement.GetProperty("data").Deserialize<T>(JsonOptions)!;
    }
}
