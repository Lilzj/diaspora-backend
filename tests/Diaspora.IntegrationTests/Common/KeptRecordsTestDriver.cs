using System.Linq.Expressions;
using Diaspora.Contracts.Community.V1;
using Diaspora.Contracts.Moderation.V1;
using Diaspora.Domain.Abstractions;
using Diaspora.Domain.Identity.Administration;
using Diaspora.Domain.Identity.Agreements;
using Diaspora.Domain.Identity.Security;
using Diaspora.Modules.Community.Domain.Enums;
using Diaspora.Modules.Community.Domain.Moderation;
using Diaspora.Modules.Financial.Application.Operations;
using Diaspora.Modules.Financial.Application.Services;
using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Financial.Domain.Ledgers;
using Diaspora.Modules.Financial.Domain.ValueObjects;
using Diaspora.Modules.Financial.Domain.Wallets;
using Diaspora.Modules.Trust.Domain;
using Diaspora.Persistence;
using Diaspora.SharedKernel.Identity;
using Diaspora.SharedKernel.Primitives;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using CommunityAction = Diaspora.Modules.Community.Domain.Enums.ModerationActionType;
using CommunityDecision = Diaspora.Modules.Community.Domain.Moderation.ModerationDecision;

namespace Diaspora.IntegrationTests.Common;

/// <summary>
/// One of everything that a receipt keeps for twelve months, and some money, which it keeps for longer (23 Dec 2026).
/// <para>
/// Written straight to the tables, as history. How each of these comes to be is tested where it is written. The question
/// here is what becomes of them when the time is up, and it is asked on both databases.
/// </para>
/// </summary>
public static class KeptRecordsTestDriver
{
    /// <param name="factory">The host.</param>
    /// <param name="member">Whom all of it is about.</param>
    /// <param name="proposedBy">Who on the staff proposed something about their account. Anybody, if not said.</param>
    public static async Task KeepOneOfEverythingAsync(
        this WebApplicationFactory<Api.Program> factory, Guid member, Guid? proposedBy = null)
    {
        ArgumentNullException.ThrowIfNull(factory);

        var (id, now) = (UserId.From(member), DateTimeOffset.UtcNow);
        var post = ContentReference.Create(CommunityContentType.Post, Guid.NewGuid());
        var removed = RemovedAdvert(id, now);
        var report = ContentReport.File(
            post, UserId.New(), ReportReasonCode.Spam, "The same advert every day.", null, now, contentAuthorId: member);
        report.IsSuccess.Should().BeTrue();

        await factory.ReadAsync(async db =>
        {
            var profile = await db.Set<TrustProfile>().FirstOrDefaultAsync(row => row.UserId == id);

            if (profile is null)
            {
                profile = TrustProfile.Open(id, now);
                db.Add(profile);
            }

            profile.Suspend("Three strikes in a year.", now);

            db.AddRange(
                SecurityEvent.Record(id, SecurityEventType.LoginFailed, SecurityEventSeverity.Warning, now),
                MemberAgreement.Record(
                    id, MemberAgreement.Documents.Terms, "kept-for-a-while", MemberAgreement.Places.SignUp, now),
                AccountActionProposal.Propose(
                    AccountActionKind.Suspend, id, UserId.From(proposedBy ?? Guid.NewGuid()), "Spam",
                    "Three adverts in one day.", null, null, now),
                removed,
                Strike.Issue(id, removed.Id, ModerationAreas.Jobs, activeStrikes: 0, now),
                Appeal.File(id, AppealType.Content, removed.Id.Value.ToString(), "It is a real job.", now),
                TrustEvent.Record(id, "note", "Only for staff", now, memberVisible: false),
                report.Value,
                CommunityDecision.Record(
                    post, CommunityAction.Approve, ModerationSource.Staff, Guid.NewGuid(), "Nothing wrong with it.",
                    "Published", "Published", now, contentAuthorId: member));

            // Written as history. Nobody is to act on it a second time.
            foreach (var row in db.ChangeTracker.Entries<IHasDomainEvents>())
            {
                row.Entity.ClearDomainEvents();
            }

            return await db.SaveChangesAsync();
        });

        using var scope = factory.Services.CreateScope();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

        // The wallets first and saved: money is only posted to a wallet that is there.
        await scope.ServiceProvider.GetRequiredService<FinancialIdentityService>()
            .GetOrCreateAsync(member, FinancialAccountType.Personal, "GBP");
        await work.SaveChangesAsync();

        var credit = await scope.ServiceProvider.GetRequiredService<CreditGrantIssuer>().IssueAsync(
            member, Money.FromMinorUnits(1_250, "GBP"), CreditKind.Compensation, "Sorry about the outage.",
            expiresAt: null, Guid.NewGuid(), Guid.NewGuid(), now);
        credit.IsSuccess.Should().BeTrue(credit.IsFailure ? credit.Error.Description : null);

        await work.SaveChangesAsync();
    }

    /// <summary>How many rows there are of everything that is kept for twelve months, by what they are.</summary>
    public static Task<Dictionary<string, int>> KeptForComplaintsAsync(
        this WebApplicationFactory<Api.Program> factory, Guid member) =>
        factory.ReadAsync(async db =>
        {
            var id = UserId.From(member);

            return new Dictionary<string, int>(StringComparer.Ordinal)
            {
                ["sign-ins and changes"] = await CountAsync<SecurityEvent>(db, row => row.UserId == id),
                ["texts agreed to"] = await CountAsync<MemberAgreement>(db, row => row.UserId == id),
                ["proposals about the account"] = await CountAsync<AccountActionProposal>(
                    db, row => row.TargetUserId == id),
                ["trust profile"] = await CountAsync<TrustProfile>(db, row => row.UserId == id),
                ["cases"] = await CountAsync<ModerationItem>(db, row => row.AuthorId == id),
                ["strikes"] = await CountAsync<Strike>(db, row => row.MemberId == id),
                ["appeals"] = await CountAsync<Appeal>(db, row => row.UserId == id),
                ["entries only staff see"] = await CountAsync<TrustEvent>(db, row => row.UserId == id),
                ["reports about posts"] = await CountAsync<ContentReport>(db, row => row.ContentAuthorId == member),
                ["decisions about posts"] = await CountAsync<CommunityDecision>(
                    db, row => row.ContentAuthorId == member)
            };
        });

    /// <summary>Every line on a member's statements, as text. The books are kept, whatever else goes.</summary>
    public static Task<List<string>> StatementAsync(this WebApplicationFactory<Api.Program> factory, Guid member) =>
        factory.ReadAsync(async db =>
        {
            var wallets = await db.Set<Wallet>().IgnoreQueryFilters()
                .Where(row => row.OwnerId == member)
                .Select(row => row.Id)
                .ToListAsync();

            return (await db.Set<LedgerEntry>().AsNoTracking()
                    .Where(row => wallets.Contains(row.WalletId))
                    .ToListAsync())
                .Select(row => $"{row.Id.Value} {row.Direction} {row.AmountMinorUnits} {row.Currency}")
                .Order(StringComparer.Ordinal)
                .ToList();
        });

    /// <summary>An advert of theirs that staff took down, and a second member of staff agreed.</summary>
    private static ModerationItem RemovedAdvert(UserId owner, DateTimeOffset now)
    {
        var staff = UserId.New();
        var item = ModerationItem.OpenForReports(
            ModerationContentTypes.Job, ModerationAreas.Jobs, Guid.NewGuid(), owner, "Care Assistant", now);

        item.AddReport(
                UserId.New(), ModerationReasonCode.AsksForFees, "FeeRequested", "Asked me for 200 euros.", "jobs",
                Guid.NewGuid(), now)
            .Should().BeTrue();
        item.Assign(staff, now);
        item.Decide(
            staff, ModerationOutcome.Remove, ModerationReasonCode.AsksForFees,
            "It asks for money before an interview.", now);
        item.CompleteSecondReview(UserId.New(), true, null, "Read it as well. Agreed.", now);

        return item;
    }

    private static Task<int> CountAsync<T>(DiasporaDbContext db, Expression<Func<T, bool>> which)
        where T : class =>
        db.Set<T>().IgnoreQueryFilters().CountAsync(which);
}
