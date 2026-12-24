using System.Net;
using System.Net.Http.Json;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Trust.Domain;
using Diaspora.Platform.Messaging.Outbox.Model;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// A refusal, a question and a withdrawal keep the reviewer's note for the team — 24 Dec 2026.
/// <para>
/// The form for a decision has two texts: what the person is told, and a note for the team. These three kept the first
/// and dropped the second without a word, so whoever opened the check next could not know that there had been one.
/// </para>
/// </summary>
[Collection(AssortedCollection.Name)]
public sealed class DecisionNotesTests : TrustOutcomeTestBase
{
    private const string Told = "The photo is too dark to read.";
    private const string Note = "The same photo came with another check last week.";

    public DecisionNotesTests(CustomWebApplicationFactory factory) : base(factory) { }

    [Theory]
    [InlineData("Reject")]
    [InlineData("NeedMoreInfo")]
    [InlineData("Revoke")]
    public async Task The_next_reviewer_reads_the_note_and_the_person_reads_what_they_are_told(string decision)
    {
        var person = await NewcomerAsync();
        var check = await AskAboutACountryAsync(person, "MU");

        if (decision == "Revoke")
        {
            await DecideAsync(check, Approve);
        }

        await DecideAsync(check, Decision(decision, Told, Note));

        (await ReadCheckAsync(await StaffAsync(), check)).Reviews[^1].Notes
            .Should().Be($"{Told}\n\nNote for the team: {Note}", "a colleague has to see which of the two was said");

        var given = await WhatThePersonIsGivenAsync(person, check);
        PlacesWith(Told, given).Should().Contain(["the check", "the copy of their data", "what is announced"]);
        PlacesWith(Note, given).Should().BeEmpty();
    }

    /// <summary>The two share one entry of the history. What did not fit into it used to be cut off.</summary>
    [Fact]
    public async Task A_note_with_no_room_beside_what_the_person_is_told_is_refused_and_not_cut()
    {
        var check = await AskAboutACountryAsync(await NewcomerAsync(), "MU");
        var reviewer = await ReviewerAsync();
        var told = new string('t', VerificationRequest.MaxRejectionDetailsLength);
        var note = new string('n', VerificationReview.MaxNotesLength - $"{told}\n\nNote for the team: ".Length);

        var refused = await reviewer.Client.PostAsJsonAsync(
            $"{Verifications}/{check}/review", Decision("NeedMoreInfo", told, $"{note}n"), JsonOptions);

        refused.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await refused.Content.ReadAsStringAsync()).Should().Contain("room for 2,000 characters");
        (await CheckAsync(check)).Status.Should().Be(VerificationStatus.Pending, "nothing was recorded");

        await DecideAsync(check, Decision("NeedMoreInfo", told, note));

        (await CheckAsync(check)).Reviews.Should().ContainSingle().Which.Notes.Should().EndWith($": {note}");
    }

    private static object Decision(string decision, string told, string note) => new
    {
        decision,
        rejectionReason = decision == "Reject" ? "ILLEGIBLE_DOCUMENT" : null,
        details = told,
        notes = note
    };

    private static IEnumerable<string> PlacesWith(string words, Dictionary<string, string> given) =>
        given.Where(place => place.Value.Contains(words, StringComparison.Ordinal)).Select(place => place.Key);

    /// <summary>Everything that tells the person about their checks, and what was announced about this one.</summary>
    private async Task<Dictionary<string, string>> WhatThePersonIsGivenAsync(Person person, Guid check)
    {
        var id = check.ToString();
        var announced = await Factory.ReadAsync(db => db.Set<OutboxMessage>().AsNoTracking()
            .Where(row => row.Payload.Contains(id))
            .Select(row => row.Payload)
            .ToListAsync());

        return new Dictionary<string, string>
        {
            ["the check"] = await person.Client.GetStringAsync($"{Verifications}/{check}"),
            ["the list"] = await person.Client.GetStringAsync(Verifications),
            ["the journey"] = await person.Client.GetStringAsync("/api/v1/trust/timeline"),
            ["the profile"] = await person.Client.GetStringAsync("/api/v1/trust/profile"),
            ["the inbox"] = await person.Client.GetStringAsync("/api/v1/notifications?take=50"),
            ["the copy of their data"] =
                string.Join('\n', (await Factory.ExportModuleAsync("Trust", person.Id)).AllValues()),
            ["what is announced"] = string.Join('\n', announced)
        };
    }
}
