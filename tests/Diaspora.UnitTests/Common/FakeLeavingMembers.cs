using Diaspora.Platform.Operations.Privacy;
using Diaspora.SharedKernel.Identity;

namespace Diaspora.UnitTests.Common;

/// <summary>
/// An <see cref="ILeavingMembers"/> that answers from a list, for tests of the readers that ask it
/// (23 Dec 2026). Nobody is leaving until a test says so.
/// </summary>
public sealed class FakeLeavingMembers : ILeavingMembers
{
    private readonly List<UserId> _leaving;

    public FakeLeavingMembers(params UserId[] leaving) => _leaving = [.. leaving];

    public void Leave(UserId userId) => _leaving.Add(userId);

    public void SignIn(UserId userId) => _leaving.Remove(userId);

    public Task<IReadOnlyList<UserId>> ListAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<UserId>>([.. _leaving]);

    public Task<bool> IncludesAsync(UserId userId, CancellationToken cancellationToken = default) =>
        Task.FromResult(_leaving.Contains(userId));
}
