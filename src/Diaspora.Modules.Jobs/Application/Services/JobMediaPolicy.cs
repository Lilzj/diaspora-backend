using Diaspora.Contracts.Media.V1;
using Diaspora.Modules.Jobs.Domain.Employers;
using Diaspora.Modules.Jobs.Domain.Identifiers;
using Diaspora.Modules.Jobs.Domain.Postings;
using Diaspora.Modules.Media.Extensibility.Access;

namespace Diaspora.Modules.Jobs.Application.Services;

/// <summary>
/// Whoever may open an employer's page sees its logo and its cover, and whoever may open a job sees its pictures.
/// <para>
/// Media has one word for all of this module's files, so the identifier may also be an application's. An application is
/// not a page that others read: what somebody sent with theirs is not looked up here, and stays private.
/// </para>
/// </summary>
public sealed class JobMediaPolicy : PageMediaPolicy
{
    private readonly IEmployerProfileRepository _employers;
    private readonly IJobPostingReader _postings;
    private readonly JobAuthorizationService _authorization;

    public JobMediaPolicy(
        IEmployerProfileRepository employers, IJobPostingReader postings, JobAuthorizationService authorization)
    {
        _employers = employers;
        _postings = postings;
        _authorization = authorization;
    }

    public override MediaOwnerType OwnerType => MediaOwnerType.Job;

    protected override async Task<bool> IsShownToCallerAsync(
        MediaAccessRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var mediaId = request.MediaId.Value;
        var employer = await _employers.GetForReadAsync(
            EmployerProfileId.From(request.OwnerId), cancellationToken);

        if (employer is not null)
        {
            return (employer.Branding.LogoMediaId == mediaId || employer.Branding.CoverMediaId == mediaId)
                && await _authorization.CanOpenAsync(employer, cancellationToken);
        }

        var posting = await _postings.GetForReadAsync(JobPostingId.From(request.OwnerId), cancellationToken);

        return posting is not null
            && posting.MediaReferences.Any(media => media.MediaId == mediaId)
            && await _authorization.CanOpenAsync(posting, cancellationToken);
    }
}
