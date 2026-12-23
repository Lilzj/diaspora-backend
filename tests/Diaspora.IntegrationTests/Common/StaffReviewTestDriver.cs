using Diaspora.Contracts.Moderation.V1;
using Diaspora.Modules.Trust.Domain;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;

namespace Diaspora.IntegrationTests.Common;

/// <summary>
/// Something a member published, in front of staff, and the end of that (23 Dec 2026).
/// <para>
/// Straight to the table. How a report opens a case and what staff can decide is tested where Trust is. A module's
/// erasure asks one thing about it: whether somebody still has to decide.
/// </para>
/// </summary>
public static class StaffReviewTestDriver
{
    /// <summary>A case that a report opened and nobody has decided, in the queue staff work from.</summary>
    /// <param name="contentType">One of <see cref="ModerationContentTypes"/>.</param>
    public static async Task<Guid> OpenReviewAsync(
        this WebApplicationFactory<Api.Program> factory, string contentType, Guid contentId, Guid owner)
    {
        ArgumentNullException.ThrowIfNull(factory);

        var now = DateTimeOffset.UtcNow;
        var item = ModerationItem.OpenForReports(
            contentType, ModerationAreas.Community, contentId, UserId.From(owner), "Reported", now);

        item.AddReport(
                UserId.New(), ModerationReasonCode.FraudOrScam, "Fraud", "Wanted the money first.", "test",
                Guid.NewGuid(), now)
            .Should().BeTrue();
        item.IsListed.Should().BeTrue("a report of fraud puts a case in front of staff on its own");
        item.ClearDomainEvents();

        await factory.ReadAsync(async db =>
        {
            db.Add(item);

            return await db.SaveChangesAsync();
        });

        return item.Id.Value;
    }

    /// <summary>
    /// Staff looked, and there is nothing left to decide: neither here nor in a case that a report about the same thing
    /// opened by itself. What a decision does to the content is the module's own business, and not done here.
    /// </summary>
    public static Task EndReviewAsync(this WebApplicationFactory<Api.Program> factory, Guid review) =>
        factory.ReadAsync(async db =>
        {
            var (staff, now) = (UserId.New(), DateTimeOffset.UtcNow);
            var about = await db.Set<ModerationItem>().AsNoTracking()
                .Where(row => row.Id == ModerationItemId.From(review))
                .Select(row => new { row.TargetType, row.ContentId })
                .SingleAsync();
            var open = await db.Set<ModerationItem>()
                .Include(row => row.Decisions)
                .Include(row => row.Reports)
                .AsSplitQuery()
                .Where(row => row.TargetType == about.TargetType && row.ContentId == about.ContentId
                    && (row.Status == ModerationQueueStatus.AIReview || row.Status == ModerationQueueStatus.PendingReview))
                .ToListAsync();

            foreach (var item in open)
            {
                item.Assign(staff, now);
                item.Decide(
                    staff, ModerationOutcome.NoAction, ModerationReasonCode.Other, "There was nothing wrong with it.", now);
                item.ClearDomainEvents();
            }

            return await db.SaveChangesAsync();
        });
}
