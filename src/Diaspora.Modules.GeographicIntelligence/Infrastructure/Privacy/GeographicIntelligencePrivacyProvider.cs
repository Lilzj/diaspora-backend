using Diaspora.Platform.Operations.Privacy;

namespace Diaspora.Modules.GeographicIntelligence.Infrastructure.Privacy;

/// <summary>
/// Answers a member's download and their deletion for a module that keeps nothing about anybody (23 Dec 2026).
/// <para>
/// <b>A module without a provider is named to the member as one that could not be asked.</b> That is right for a
/// module somebody forgot, and it was wrong for this one: every member was told that their area statistics were
/// missing from their file and would stay after they left. There are none. This module owns no table
/// (<see cref="GeographicIntelligenceModuleMetadata.OwnsNoSchema"/>), and what it serves is worked out from other
/// modules' facts at the moment it is asked for. Those modules answer for what they hold.
/// </para>
/// <para>
/// No line at all, rather than one that says nothing is held: there is no set of data here to name.
/// </para>
/// </summary>
public sealed class GeographicIntelligencePrivacyProvider : IDataErasureProvider, IDataExportProvider
{
    public string Module => GeographicIntelligenceModuleMetadata.Name;

    public Task<IReadOnlyList<ErasureResult>> PreviewAsync(
        Guid userId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<ErasureResult>>([]);

    public Task<IReadOnlyList<ErasureResult>> EraseAsync(
        Guid userId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<ErasureResult>>([]);

    public Task<IReadOnlyList<ExportSection>> ExportAsync(
        Guid userId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<ExportSection>>([]);
}
