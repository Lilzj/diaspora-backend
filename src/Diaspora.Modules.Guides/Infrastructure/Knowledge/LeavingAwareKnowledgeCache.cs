using System.Security.Cryptography;
using System.Text;
using Diaspora.Modules.Guides.Extensibility.Caching;
using Diaspora.Platform.Operations.Privacy;

namespace Diaspora.Modules.Guides.Infrastructure.Knowledge;

/// <summary>
/// Serves a composed page only while the same members are waiting for their account to be deleted as when it was
/// composed (23 Dec 2026).
/// <para>
/// A page holds the cards of its guides and the counts beside them. One built a minute before an author asked
/// would go on showing their guides, and one built while they waited would go on without them after they signed
/// in. So the key says who was left out. With nobody waiting it is the key it always was.
/// </para>
/// <para>
/// Scoped, because who is waiting is asked once a request. The pages themselves are kept where they were, and
/// for as long.
/// </para>
/// </summary>
public sealed class LeavingAwareKnowledgeCache : IKnowledgeCache
{
    private readonly IKnowledgeCache _pages;
    private readonly ILeavingMembers _leaving;

    public LeavingAwareKnowledgeCache(IKnowledgeCache pages, ILeavingMembers leaving)
    {
        ArgumentNullException.ThrowIfNull(pages);
        ArgumentNullException.ThrowIfNull(leaving);

        _pages = pages;
        _leaving = leaving;
    }

    public string Name => _pages.Name;

    public bool IsEnabled => _pages.IsEnabled;

    public async Task<T?> GetAsync<T>(string key, CancellationToken cancellationToken = default)
        where T : class =>
        await _pages.GetAsync<T>(await KeyAsync(key, cancellationToken), cancellationToken);

    public async Task SetAsync<T>(
        string key,
        T value,
        TimeSpan? timeToLive = null,
        CancellationToken cancellationToken = default)
        where T : class =>
        await _pages.SetAsync(await KeyAsync(key, cancellationToken), value, timeToLive, cancellationToken);

    public Task InvalidateAsync(string keyPrefix, CancellationToken cancellationToken = default) =>
        _pages.InvalidateAsync(keyPrefix, cancellationToken);

    public Task InvalidateCountryAsync(string countryCode, CancellationToken cancellationToken = default) =>
        _pages.InvalidateCountryAsync(countryCode, cancellationToken);

    public Task InvalidateCatalogueAsync(CancellationToken cancellationToken = default) =>
        _pages.InvalidateCatalogueAsync(cancellationToken);

    /// <summary>Said at the end of the key, so that dropping everything under a prefix still drops it.</summary>
    private async Task<string> KeyAsync(string key, CancellationToken cancellationToken)
    {
        var leaving = await _leaving.ListAsync(cancellationToken);

        if (leaving.Count == 0)
        {
            return key;
        }

        var members = string.Join(',', leaving.Select(member => member.Value).Order());

        return $"{key}:without:{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(members)))}";
    }
}
