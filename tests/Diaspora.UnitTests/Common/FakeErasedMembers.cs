using Diaspora.Platform.Operations.Privacy;

namespace Diaspora.UnitTests.Common;

/// <summary>
/// An <see cref="IErasedMemberCheck"/> that answers from a list, for tests of the writers that ask it
/// (21 Dec 2026). Nobody is erased until a test says so, which is how the suites written before the check
/// existed keep testing what they always tested.
/// </summary>
public sealed class FakeErasedMembers : IErasedMemberCheck
{
    private readonly HashSet<Guid> _erased = [];

    public FakeErasedMembers(params Guid[] erased)
    {
        ArgumentNullException.ThrowIfNull(erased);

        foreach (var userId in erased)
        {
            _erased.Add(userId);
        }
    }

    /// <summary>How many times anything asked.</summary>
    public int Asked { get; private set; }

    public void Erase(Guid userId) => _erased.Add(userId);

    public Task<bool> IsErasedAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        Asked++;

        return Task.FromResult(_erased.Contains(userId));
    }
}
