using Diaspora.Domain.Identity.Users;
using Diaspora.Modules.Creator.Domain.Activity;
using Diaspora.Modules.Creator.Domain.Creators;
using Diaspora.Modules.Notifications.Domain.Inboxes;
using Diaspora.Modules.Notifications.Domain.Notifications;
using Diaspora.Modules.Recommendations.Domain.Signals;
using Diaspora.Modules.Trust.Domain;
using Diaspora.Persistence;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;

namespace Diaspora.IntegrationTests.Common;

/// <summary>
/// How many rows each of the writers that answer events holds about one member, deleted rows included
/// (22 Dec 2026). Compared before and after a delivery it says whether an event wrote about them, which is
/// the question every erasure test asks of the events its module raises.
/// </summary>
public sealed record MemberFootprint(
    int Notifications,
    int Inboxes,
    int Signals,
    int TrustProfiles,
    int ReputationProfiles,
    int ReputationEvents,
    int TrustTimeline,
    int CreatorProfiles,
    int CreatorActivity);

/// <summary>Reads a <see cref="MemberFootprint"/>, and sets the account up for the tests that need one.</summary>
public static class MemberFootprintDriver
{
    public static Task<MemberFootprint> FootprintAsync(
        this WebApplicationFactory<Api.Program> factory, Guid member) =>
        factory.ReadAsync(async db =>
        {
            var id = UserId.From(member);

            var reputation = await db.Set<ReputationProfile>().IgnoreQueryFilters()
                .Where(row => row.UserId == id)
                .Select(row => row.Id)
                .ToListAsync();

            return new MemberFootprint(
                await db.Set<Notification>().IgnoreQueryFilters().CountAsync(row => row.RecipientUserId == id),
                await db.Set<UserInbox>().IgnoreQueryFilters().CountAsync(row => row.UserId == id),
                await db.Set<UserSignal>().IgnoreQueryFilters().CountAsync(row => row.UserId == id),
                await db.Set<TrustProfile>().IgnoreQueryFilters().CountAsync(row => row.UserId == id),
                reputation.Count,
                await db.Set<ReputationEvent>().IgnoreQueryFilters().CountAsync(row => reputation.Contains(row.ProfileId)),
                await db.Set<TrustEvent>().IgnoreQueryFilters().CountAsync(row => row.UserId == id),
                await db.Set<CreatorProfile>().IgnoreQueryFilters().CountAsync(row => row.UserId == member),
                await db.Set<CreatorActivityEntry>().IgnoreQueryFilters().CountAsync(row => row.UserId == member));
        });

    /// <summary>
    /// Puts the end of the member's thirty days where a test needs it: behind them for an account the sweep
    /// would erase now, ahead for one still waiting.
    /// </summary>
    public static async Task DeletionDueAtAsync(
        this WebApplicationFactory<Api.Program> factory, Guid member, DateTimeOffset when)
    {
        await factory.ReadAsync(async db =>
        {
            var id = UserId.From(member);
            var user = await db.Set<User>().FirstAsync(candidate => candidate.Id == id);

            if (!user.IsDeletionScheduled)
            {
                user.ScheduleDeletion(DateTimeOffset.UtcNow, TimeSpan.FromDays(30)).IsSuccess.Should().BeTrue();
            }

            db.Entry(user).Property(nameof(User.DeletionScheduledFor)).CurrentValue = when;

            return await db.SaveChangesAsync();
        });
    }
}
