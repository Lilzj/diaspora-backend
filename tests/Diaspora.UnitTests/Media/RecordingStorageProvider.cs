using Diaspora.Modules.Media.Domain.ValueObjects;
using Diaspora.Modules.Media.Extensibility.Storage;

namespace Diaspora.UnitTests.Media;

/// <summary>
/// A storage provider that records every prefix it is asked to delete, and can be told to fail — for the
/// tests of erasing media, where the order of the outside effect and the database's is the thing under
/// test (21 Dec 2026).
/// </summary>
internal sealed class RecordingStorageProvider : IMediaStorageProvider
{
    public const string ProviderName = "recording";

    private int _deleteCalls;

    /// <summary>The prefixes deleted, in order.</summary>
    public List<string> DeletedPrefixes { get; } = [];

    /// <summary>The objects a test put here by name. What an asset holds is deleted by its prefix instead.</summary>
    public HashSet<string> Objects { get; } = [];

    /// <summary>Called as each delete arrives, before it is recorded — where a test looks at the database.</summary>
    public Action<string>? OnDelete { get; set; }

    /// <summary>The delete, counting from one, that throws instead of deleting. Null for none.</summary>
    public int? FailOnCall { get; set; }

    public string Name => ProviderName;

    public string DefaultContainer => "box";

    public StorageCapability Capabilities => StorageCapability.None;

    public Task DeletePrefixAsync(string container, string prefix, CancellationToken cancellationToken = default)
    {
        if (++_deleteCalls == FailOnCall)
        {
            throw new IOException("The object store did not answer.");
        }

        OnDelete?.Invoke(prefix);
        DeletedPrefixes.Add(prefix);

        return Task.CompletedTask;
    }

    public Task<StorageWriteResult> WriteAsync(
        StorageWriteRequest request, CancellationToken cancellationToken = default) =>
        Task.FromResult(new StorageWriteResult { Key = request.Key, SizeInBytes = 0 });

    public Task<Stream?> OpenReadAsync(
        string container, StorageKey key, CancellationToken cancellationToken = default) =>
        Task.FromResult<Stream?>(null);

    public Task<Stream?> OpenRangeAsync(
        string container,
        StorageKey key,
        long offset,
        long? length,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<Stream?>(null);

    public Task<bool> ExistsAsync(
        string container, StorageKey key, CancellationToken cancellationToken = default) =>
        Task.FromResult(Objects.Contains(key.Value));

    public Task<StorageObjectInfo?> DescribeAsync(
        string container, StorageKey key, CancellationToken cancellationToken = default) =>
        Task.FromResult<StorageObjectInfo?>(null);

    public Task DeleteAsync(
        string container, StorageKey key, CancellationToken cancellationToken = default)
    {
        Objects.Remove(key.Value);

        return Task.CompletedTask;
    }

    public Task<Uri?> CreatePresignedReadUrlAsync(
        string container,
        StorageKey key,
        TimeSpan lifetime,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<Uri?>(null);

    public Task<Uri?> CreatePresignedWriteUrlAsync(
        string container,
        StorageKey key,
        MediaContentType contentType,
        TimeSpan lifetime,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<Uri?>(null);

    public Task<StorageWriteResult> ComposeAsync(
        string container,
        IReadOnlyList<StorageKey> parts,
        StorageKey destination,
        MediaContentType contentType,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new StorageWriteResult { Key = destination, SizeInBytes = 0 });

    public Task<bool> IsHealthyAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);
}
