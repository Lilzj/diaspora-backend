using System.Net;
using System.Net.Http.Json;
using Diaspora.Application.Identity.Abstractions;
using Diaspora.Contracts.Identity.V1.Requests;
using Diaspora.Domain.Abstractions;
using Diaspora.Domain.Identity.Repositories;
using Diaspora.Domain.Identity.Security;
using Diaspora.Domain.Identity.Sessions;
using Diaspora.Domain.Identity.Users;
using Diaspora.Infrastructure.Identity.Hosting;
using Diaspora.IntegrationTests.Common;
using Diaspora.Persistence;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Diaspora.IntegrationTests.Identity;

/// <summary>
/// The erasure at the end of the wait, on PostgreSQL — 21 Dec 2026. Identity's own erasure draws the
/// erased account's placeholder number from a sequence SQLite does not have, so only here does the
/// whole path run: the request, the sweep, every module's real erasure and the save after it, with no
/// transaction around them. Skipped unless <see cref="PostgresTestDatabase"/> names a migrated,
/// disposable database.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class AccountErasurePostgresTests : IdentityTestBase<PostgresWebApplicationFactory>
{
    public AccountErasurePostgresTests(PostgresWebApplicationFactory factory) : base(factory) { }

    [PostgresFact]
    public async Task When_the_wait_ends_the_platforms_own_erasure_removes_the_person()
    {
        var (phone, auth) = await RegisterAndVerifyAsync();
        await ConfirmEmailOnAccountAsync(auth.User.Id);
        Api.Authenticate(auth.Tokens.AccessToken);

        var requested = await HttpClient.PostAsJsonAsync(
            "/api/v1/privacy/deletion", new { currentPassword = ValidPassword, confirmation = "DELETE" });
        requested.StatusCode.Should().Be(HttpStatusCode.OK, await requested.Content.ReadAsStringAsync());

        await MoveDeletionDateAsync(auth.User.Id, DateTimeOffset.UtcNow.AddMinutes(-1));

        await Factory.Services.GetServices<IHostedService>().OfType<AccountErasureSweep>().Single().RunOnceAsync();

        using (var scope = Factory.Services.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<DiasporaDbContext>();
            var id = UserId.From(auth.User.Id);

            var erased = await context.Set<User>().IgnoreQueryFilters().AsNoTracking().FirstAsync(user => user.Id == id);
            erased.IsAnonymized.Should().BeTrue();
            erased.FullName.Value.Should().Be("Deleted member");
            erased.PhoneNumber.Value.Should().StartWith("+999", "the placeholder comes from the sequence");
            erased.Email.Should().BeNull();
            erased.DeletionScheduledFor.Should().BeNull();

            (await context.Set<UserSession>().IgnoreQueryFilters().CountAsync(session => session.UserId == id))
                .Should().Be(0);

            (await context.Set<SecurityEvent>().IgnoreQueryFilters()
                    .Where(entry => entry.UserId == id)
                    .Select(entry => entry.Type)
                    .ToListAsync())
                .Should().Contain(SecurityEventType.AccountErased);
        }

        Factory.AccountDeletionMail.To(EmailFor(phone)).Select(notice => notice.Stage)
            .Should().Equal(AccountDeletionNoticeStage.Requested, AccountDeletionNoticeStage.Completed);

        Api.ClearAuthentication();
        (await Api.LoginAsync(new LoginRequest { Email = EmailFor(phone), Password = ValidPassword }))
            .StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    private async Task ConfirmEmailOnAccountAsync(Guid userId)
    {
        using var scope = Factory.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<IUserRepository>();
        var user = await users.GetByIdAsync(UserId.From(userId));
        user!.ConfirmEmailVerified(user.Email!, DateTimeOffset.UtcNow).IsSuccess.Should().BeTrue();
        users.Update(user);
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
    }

    private async Task MoveDeletionDateAsync(Guid userId, DateTimeOffset when)
    {
        using var scope = Factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<DiasporaDbContext>();
        var id = UserId.From(userId);

        var user = await context.Set<User>().FirstAsync(candidate => candidate.Id == id);
        context.Entry(user).Property(nameof(User.DeletionScheduledFor)).CurrentValue = when;

        await context.SaveChangesAsync();
    }
}
