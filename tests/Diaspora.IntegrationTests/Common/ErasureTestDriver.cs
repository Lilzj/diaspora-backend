using Diaspora.Domain.Abstractions;
using Diaspora.Domain.Identity.Repositories;
using Diaspora.Persistence.Identity;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Diaspora.IntegrationTests.Common;

/// <summary>
/// Erases an account the way Identity's own erasure leaves it, on SQLite (21 Dec 2026).
/// <para>
/// Identity's erasure draws the placeholder number from a PostgreSQL sequence this suite does not have, so
/// this does to the account what it does — a placeholder from a range of its own, the tombstone name, the
/// account closed and soft-deleted — through the domain, and saves. What happens next is the platform's:
/// the events the erasure raises go to the outbox, and every module that asks finds an erased member.
/// </para>
/// </summary>
public static class ErasureTestDriver
{
    /// <summary>Far above anything the sequence or <see cref="RecordingAccountErasureService"/> reaches.</summary>
    private static long _placeholders = 88_000_000_000;

    public static async Task EraseAccountAsync(this WebApplicationFactory<Api.Program> factory, Guid userId)
    {
        ArgumentNullException.ThrowIfNull(factory);

        using var scope = factory.Services.CreateScope();

        var users = scope.ServiceProvider.GetRequiredService<IUserRepository>();
        var user = await users.GetByIdAsync(UserId.From(userId));

        user.Should().NotBeNull("only an account that exists can be erased");

        user!.Anonymize(
                IdentityPrivacy.TombstoneNumber(Interlocked.Increment(ref _placeholders)),
                IdentityPrivacy.TombstoneName(),
                DateTimeOffset.UtcNow)
            .IsSuccess.Should().BeTrue();

        users.Update(user);

        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
    }
}
