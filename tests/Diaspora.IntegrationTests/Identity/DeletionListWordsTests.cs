using Diaspora.Domain.Identity.Security;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.GeographicIntelligence;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Diaspora.IntegrationTests.Identity;

/// <summary>
/// What everybody reads about their account when they ask what a deletion does — 23 Dec 2026. A member who has only
/// just joined sees these lines and hardly any others, so they have to be true and plain.
/// </summary>
[Collection(IdentityCollection.Name)]
public sealed class DeletionListWordsTests : PooledIdentityTestBase
{
    public DeletionListWordsTests(CustomWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task The_record_of_sign_ins_says_how_long_it_is_kept_and_what_is_in_it()
    {
        var member = await JoinAsync();

        var kept = (await Factory.PreviewModuleAsync("Identity", member)).Result("security activity");

        kept.Outcome.Should().Be(ErasureOutcome.Retained);
        kept.Reason.Should().Be(
            "Kept for 12 months in case your account was misused, then deleted. It includes the devices and internet "
            + "addresses you signed in from.");

        var recorded = await Factory.ReadAsync(db => db.Set<SecurityEvent>().AsNoTracking()
            .Where(entry => entry.UserId == UserId.From(member))
            .ToListAsync());

        kept.RecordsAffected.Should().Be(recorded.Count).And.BePositive();
    }

    [Fact]
    public async Task A_set_with_nothing_in_it_is_not_said_to_be_deleted()
    {
        var member = await JoinAsync();

        var preview = await Factory.PreviewModuleAsync("Identity", member);

        preview.Outcome("sessions").Outcome.Should().Be(ErasureOutcome.Deleted, "they are signed in");
        preview.Should().OnlyContain(
            result => (result.Outcome == ErasureOutcome.NothingHeld) == (result.RecordsAffected == 0));

        // Somebody the account's tables have never heard of.
        (await Factory.PreviewModuleAsync("Identity", Guid.NewGuid())).ShouldHoldNothing();
    }

    /// <summary>
    /// Every member was told that their area statistics were not in their file and would stay after they left. There
    /// are none: the module has no table to keep them in. A table added to it one day needs an answer of its own.
    /// </summary>
    [Fact]
    public async Task Nobody_is_told_that_area_statistics_about_them_were_left_out()
    {
        var member = await JoinAsync();

        var deletion = await Factory.PreviewAccountErasureAsync(member);
        deletion.ModulesWithoutErasureProvider.Should().NotContain(GeographicIntelligenceModuleMetadata.Name);
        deletion.Results.Should().NotContain(result => result.Module == GeographicIntelligenceModuleMetadata.Name);

        var download = await Factory.ExportAccountAsync(member);
        download.ModulesWithoutExportProvider.Should().NotContain(GeographicIntelligenceModuleMetadata.Name);
        download.Sections.Should().NotContain(section => section.Module == GeographicIntelligenceModuleMetadata.Name);

        var tables = await Factory.ReadAsync(db => Task.FromResult(db.Model.GetEntityTypes()
            .Where(type => type.ClrType.Assembly == typeof(GeographicIntelligenceModule).Assembly)
            .Select(type => type.ClrType.Name)
            .ToList()));
        tables.Should().BeEmpty("its answer is that it holds nothing about anybody");
    }

    private async Task<Guid> JoinAsync() => (await RegisterVerifiedMemberAsync()).Auth.User.Id;
}
