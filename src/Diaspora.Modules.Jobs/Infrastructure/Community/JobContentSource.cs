using Diaspora.Contracts.Community.V1;
using Diaspora.Modules.Community.Extensibility.Content;
using Diaspora.Modules.Jobs.Application.Services;
using Diaspora.Modules.Jobs.Domain.Employers;
using Diaspora.Modules.Jobs.Domain.Enums;
using Diaspora.Modules.Jobs.Domain.Identifiers;
using Diaspora.Modules.Jobs.Domain.Policies;
using Diaspora.Modules.Jobs.Domain.Postings;

namespace Diaspora.Modules.Jobs.Infrastructure.Community;

/// <summary>
/// Makes a job posting reportable and moderatable through B6.
/// <para>
/// <b>Why this did not exist, and what it cost.</b> <see cref="CommunityContentType.Job"/> has been
/// in B6's enum since it shipped, and this module's own <c>.csproj</c> already documents
/// <c>ICommunityContentSource</c> as a deliberate dependency — *"CommunityContentType.Job has
/// existed since"*. The class was never written, so <c>ContentReferenceResolver</c> rejected the
/// type and <c>POST /community/reports</c> answered
/// <c>community.content.type-unsupported</c> for every job. <b>A job advert was the one thing on
/// this platform a member could not flag</b>, which matters more here than elsewhere: a fraudulent
/// advert asking for an application fee is a known diaspora harm, and the client's report modal had
/// to carry a sentence saying so.
/// </para>
/// <para>
/// <b>Reportable, not commentable.</b> <see cref="ContentDescriptor.AcceptsComments"/> is false for
/// every posting. A public comment thread under a job advert is a different product decision — it
/// exposes who is interested in a role to their current employer — and this class exists to close a
/// safety gap rather than to make one. B6 refuses the comment and serves the report from the same
/// descriptor, which is precisely the granularity the interface offers.
/// </para>
/// <para>
/// <b>Visibility is narrowed, never widened.</b> A draft or closed posting is described as private,
/// so a report about it cannot surface the posting anywhere a reader could not already see it.
/// </para>
/// </summary>
public sealed class JobContentSource : IReadableContentSource
{
    private readonly IJobPostingRepository _postings;
    private readonly IJobPostingReader _reader;
    private readonly IEmployerProfileRepository _employers;
    private readonly JobAuthorizationService _authorization;

    public JobContentSource(
        IJobPostingRepository postings,
        IJobPostingReader reader,
        IEmployerProfileRepository employers,
        JobAuthorizationService authorization)
    {
        _postings = postings;
        _reader = reader;
        _employers = employers;
        _authorization = authorization;
    }

    public CommunityContentType ContentType => CommunityContentType.Job;

    public async Task<bool> CanReadAsync(Guid contentId, CancellationToken cancellationToken = default) =>
        await _reader.GetForReadAsync(JobPostingId.From(contentId), cancellationToken) is { } posting
        && await _authorization.CanOpenAsync(posting, cancellationToken);

    /// <summary>
    /// Whoever finds the job, as for applying. Somebody who applied for one that is gone still opens its page, as the
    /// record of what they applied for, and reads it.
    /// </summary>
    public async Task<bool> CanActOnAsync(Guid contentId, CancellationToken cancellationToken = default) =>
        await _reader.GetForReadAsync(JobPostingId.From(contentId), cancellationToken) is { } posting
        && await _authorization.CanSeeAsync(posting, cancellationToken);

    public async Task<ContentDescriptor?> DescribeAsync(
        Guid contentId, CancellationToken cancellationToken = default)
    {
        if (contentId == Guid.Empty)
        {
            return null;
        }

        var posting = await _postings.GetIncludingDeletedAsync(
            JobPostingId.From(contentId), cancellationToken);

        // Null rather than a "missing" descriptor: a report about a posting that has never existed
        // is a mistake to refuse, not a withdrawal to explain. B6 answers
        // `community.content.not-found`, which is the honest 404.
        return posting is null
            ? null
            : Describe(posting, await _employers.FindHiddenByLeavingAsync([posting.EmployerId], cancellationToken));
    }

    public async Task<IReadOnlyDictionary<Guid, ContentDescriptor>> DescribeManyAsync(
        IReadOnlyCollection<Guid> contentIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(contentIds);

        var described = new Dictionary<Guid, ContentDescriptor>();

        if (contentIds.Count == 0)
        {
            return described;
        }

        // One batched read. B6 batches its own calls, so this is bounded by a page of the
        // moderation queue rather than by the whole board.
        var postings = await _postings.GetManyAsync(
            [.. contentIds.Where(id => id != Guid.Empty).Distinct().Select(JobPostingId.From)],
            cancellationToken);

        var hidden = await _employers.FindHiddenByLeavingAsync(
            [.. postings.Select(posting => posting.EmployerId)], cancellationToken);

        foreach (var posting in postings)
        {
            described[posting.Id.Value] = Describe(posting, hidden);
        }

        return described;
    }

    // ApplyModerationAsync is gone (7 Nov 2026). Staff act on an advert only by deciding its Trust
    // case, carried out by JobModerationTarget; this hook recorded the poster as the moderator.

    private static ContentDescriptor Describe(
        JobPosting posting, IReadOnlySet<EmployerProfileId> hidden) => new()
    {
        Reference = ContentReference.Create(CommunityContentType.Job, posting.Id.Value),

        // The member who created the advert, not the employer profile. B6's model is about people:
        // a report is filed against whoever is answerable for the content.
        AuthorId = posting.CreatedByUserId.Value,
        Title = posting.Title.Value,

        // Nobody can open one whose employer is waiting for their account to be deleted, so nobody saves it,
        // shares it or reports it.
        Exists = !posting.IsDeleted && !hidden.Contains(posting.EmployerId),
        Visibility = ToCommunityVisibility(posting),
        CountryCode = posting.Location.CountryCode,
        AreaId = posting.Location.AreaId,

        // See the class note. A job posting is reportable and is not a comment thread.
        AcceptsComments = false
    };

    /// <summary>
    /// Projects B9's audience onto B6's, narrowing wherever the two do not line up.
    /// <para>
    /// B6 has no <c>Unlisted</c>, so a link-shared posting maps to its members-only band rather than
    /// to <c>Public</c>. A posting that is not publicly visible — draft, closed, filled — is private
    /// whatever its visibility field says, because the status is the stronger statement.
    /// </para>
    /// </summary>
    private static VisibilityLevel ToCommunityVisibility(JobPosting posting)
    {
        if (!JobStatusTransitions.IsPubliclyVisible(posting.Status))
        {
            return VisibilityLevel.Private;
        }

        return posting.Visibility switch
        {
            JobVisibility.Public => VisibilityLevel.Public,
            JobVisibility.Unlisted => VisibilityLevel.Members,
            _ => VisibilityLevel.Private
        };
    }
}
