using Diaspora.Domain.Abstractions;
using Diaspora.Modules.Trust.Domain;
using Diaspora.Modules.Trust.Extensibility;
using Diaspora.Modules.Trust.Observability;
using Diaspora.Modules.Trust.Persistence;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;
using Diaspora.SharedKernel.Results;

namespace Diaspora.Modules.Trust.Application.Services;

/// <summary>
/// Opens a verification case, or takes the answer to one whose reviewer asked for more. The one implementation of
/// that workflow in the module.
/// <para>
/// <b>Extracted in B3.0.2 so the HTTP route and the in-process contract cannot drift.</b> Before
/// this existed there was one submission path, in a command handler, and adding a second entry
/// point would have meant either duplicating the workflow — the provisioning, the type handler's
/// validation, the queueing, the automatic-decision pass, the timeline entry — or having the new
/// contract dispatch a command and inherit an authorisation attribute written for a different
/// caller. Both were worse than moving the workflow down a layer.
/// </para>
/// <para>
/// <b>What it does not decide is the duplicate policy.</b> It reports that a matching case
/// exists; the caller chooses what that means. A member resubmitting from their own screen is
/// making a mistake and gets a 409; a module retrying after a timeout is doing the right thing
/// and gets the original case back. Same detection, different answer, and the difference belongs
/// with the caller rather than buried here.
/// </para>
/// <para>
/// <b>A form that answers a reviewer is not a duplicate (23 Dec 2026).</b> It was refused as one, so nobody could send
/// what they had been asked for. <see cref="IsAnswer"/> tells the two apart, for either caller.
/// </para>
/// </summary>
public sealed class VerificationSubmissionCoordinator
{
    private readonly IVerificationRequestRepository _verifications;
    private readonly TrustProfileProvisioner _provisioner;
    private readonly ITrustEventRepository _timeline;
    private readonly VerificationTypeHandlerRegistry _handlers;
    private readonly VerificationGrantApplier _grants;
    private readonly BadgeEvaluator _badges;
    private readonly ReviewFiles _files;
    private readonly IErasedMemberCheck _erased;
    private readonly IMemberProfileService _members;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IClock _clock;

    public VerificationSubmissionCoordinator(
        IVerificationRequestRepository verifications,
        TrustProfileProvisioner provisioner,
        ITrustEventRepository timeline,
        VerificationTypeHandlerRegistry handlers,
        VerificationGrantApplier grants,
        BadgeEvaluator badges,
        ReviewFiles files,
        IErasedMemberCheck erased,
        IMemberProfileService members,
        IUnitOfWork unitOfWork,
        IClock clock)
    {
        _verifications = verifications;
        _provisioner = provisioner;
        _timeline = timeline;
        _handlers = handlers;
        _grants = grants;
        _badges = badges;
        _files = files;
        _erased = erased;
        _members = members;
        _unitOfWork = unitOfWork;
        _clock = clock;
    }

    /// <summary>
    /// Finds the case this submission would duplicate, if there is one.
    /// <para>
    /// Three checks, narrowing. The correlation identifier is the strongest — an exact "this is
    /// the same submission" from the caller — and is deliberately not filtered by status: a
    /// retry must find the original even after it was decided, or a replayed message reopens a
    /// question that has already been answered.
    /// </para>
    /// </summary>
    public async Task<VerificationRequest?> FindDuplicateAsync(
        VerificationSubmissionInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);

        if (input.CorrelationId is { } correlation)
        {
            var byCorrelation = await _verifications.GetByCorrelationAsync(
                correlation, cancellationToken);

            if (byCorrelation is not null)
            {
                return byCorrelation;
            }
        }

        // A subject-scoped claim is identified by its subject, not by who raised it: two
        // co-owners submitting for one business are making one claim, and one owner submitting
        // for two businesses is making two. Keying on the member would get both backwards.
        if (!string.IsNullOrWhiteSpace(input.SubjectType))
        {
            // Two names on one page are two questions (24 Dec 2026).
            var name = input.Type == VerificationType.PageName ? input.SubjectName : null;

            return await _verifications.GetOpenBySubjectAsync(
                input.Type, input.SubjectType, input.SubjectId, name, cancellationToken);
        }

        return await _verifications.GetOpenByTypeAsync(
            input.UserId, input.Type, cancellationToken);
    }

    /// <summary>
    /// Whether a form that would repeat this check is the answer to its reviewer instead (23 Dec 2026).
    /// <para>
    /// The reviewer has to have asked for more, the form has to come from the person they asked, and it has to bring
    /// something they have not had: a file, or words. A message that is delivered twice brings neither, and one that
    /// carries the check's own correlation identifier is the first form again, whatever it brings.
    /// </para>
    /// </summary>
    public static bool IsAnswer(VerificationSubmissionInput input, VerificationRequest check)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(check);

        return check.Status == VerificationStatus.NeedMoreInfo
            && check.UserId == input.UserId
            && (input.CorrelationId is null || input.CorrelationId != check.CorrelationId)
            && (input.Documents.Any(document => !check.HasFile(document.StorageKey))
                || input.Evidence.Any(evidence =>
                    !check.HasFile(VerificationDocument.MediaStorageKey(evidence.MediaId)))
                || !check.HasFile(input.SelfieReference)
                || !check.HasWords(input.SupportingNotes));
    }

    /// <summary>
    /// Runs the submission: opens the request, attaches evidence, lets the type's handler check
    /// it, queues it, gives the type's rule a chance to decide, records the timeline entry and
    /// saves. Transactional, and re-entrant — a module submitting from inside its own
    /// transaction joins it rather than opening a nested one.
    /// <para>
    /// <b>Refused for a member whose account has been deleted (23 Dec 2026).</b> A phone or an email confirmed just
    /// before the deletion reaches Trust just after it. The check it would repeat went with the account, so nothing
    /// else would stop it, and it would bring back the checks, the profile and the badge that were just deleted.
    /// </para>
    /// <para>
    /// <b>Refused when a file it names is not the member's own upload, or is gone (23 Dec 2026).</b> The files are kept
    /// with the check, in the same save. A reviewer used to open one that had waited two days and find them deleted.
    /// </para>
    /// </summary>
    public Task<Result<VerificationRequest>> SubmitAsync(
        VerificationSubmissionInput input, CancellationToken cancellationToken = default) =>
        SendAsync(input, waiting: null, cancellationToken);

    /// <summary>
    /// Takes a form as the answer to a reviewer (23 Dec 2026): puts what it brings on the check they asked about,
    /// leaves what it does not mention as it was, and sends the check back to the queue.
    /// <para>
    /// <b>A rule that refuses a first form refuses this one, and leaves the check waiting.</b> Refusing the check would
    /// throw away everything the reviewer has read, over a document that the person can replace in a minute. No rule
    /// approves an answer: a reviewer is waiting for it.
    /// </para>
    /// <para>
    /// <b>The files it adds are kept with the check, as the first ones were,</b> and refused when they are not the
    /// member's own.
    /// </para>
    /// <para>
    /// The check is the one <see cref="FindDuplicateAsync"/> gave, and <see cref="IsAnswer"/> has said that this
    /// answers it.
    /// </para>
    /// </summary>
    public Task<Result<VerificationRequest>> AnswerAsync(
        VerificationSubmissionInput input,
        VerificationRequest waiting,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(waiting);

        return SendAsync(input, waiting, cancellationToken);
    }

    /// <summary>Both ways through one door, so that whoever may not send a form may not send an answer either.</summary>
    private async Task<Result<VerificationRequest>> SendAsync(
        VerificationSubmissionInput input, VerificationRequest? waiting, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);

        var handler = _handlers.For(input.Type);

        if (handler is null)
        {
            return Result.Failure<VerificationRequest>(TrustErrors.VerificationTypeUnsupported);
        }

        // Asked here and not at each way in, so that none of them can leave it out.
        if (input.AskedBy != handler.WhoMayAsk)
        {
            return Result.Failure<VerificationRequest>(TrustErrors.VerificationNotRequestable);
        }

        // About one page, so it has to say which.
        if (input.Type.IsAboutAPage() && input.SubjectId is null)
        {
            return Result.Failure<VerificationRequest>(TrustErrors.VerificationNeedsItsPage);
        }

        if (await _erased.IsErasedAsync(input.UserId.Value, cancellationToken))
        {
            return Result.Failure<VerificationRequest>(TrustErrors.ProfileNotFound);
        }

        return await _unitOfWork.ExecuteTransactionalAsync(
            async token =>
            {
                var now = _clock.UtcNow;

                if (waiting is not null)
                {
                    return await TakeAnswerAsync(input, waiting, handler, now, token);
                }

                // The member must have a trust profile before anything references it.
                await _provisioner.GetOrCreateBothAsync(input.UserId, token);

                var verification = VerificationRequest.Open(input.UserId, input.Type, now);

                verification.WithSubject(
                    input.SubjectType,
                    input.SubjectId,
                    input.CorrelationId,
                    input.RequestedBy,
                    input.Metadata,
                    await NameAsync(input, token));

                Fill(verification, input, now);

                // The handler checks its own type's requirements before anything is queued, so
                // a submission missing its selfie is refused here rather than wasting a review
                // slot.
                var problems = handler.Validate(verification);

                if (problems.Count > 0)
                {
                    return Unfit(problems);
                }

                // Before anything about the check is staged. A refusal leaves nothing behind.
                if (!await _files.KeepAsync(verification, token))
                {
                    return Result.Failure<VerificationRequest>(TrustErrors.DocumentNotFound);
                }

                await _verifications.AddAsync(verification, token);

                verification.Queue(now, handler.ReviewSla);

                ApplyAutomaticDecision(handler, verification, now);

                // An automatic approval is still an approval. Until B3.0.6 this marked the
                // request Approved and stopped: no grant, no award, nothing on the member's
                // journey. It never showed because nothing submitted a type that auto-approves.
                if (verification.Status == VerificationStatus.Approved)
                {
                    var granted = await _grants.ApplyApprovalAsync(
                        verification,
                        "Confirmed automatically. This type needs no documents and no reviewer.",
                        now,
                        token);

                    // Badges follow standing here exactly as they do after a reviewer's
                    // decision. The reputation profile is the one the provisioner created at
                    // the top of this method.
                    var (_, reputation) = await _provisioner.GetOrCreateBothAsync(
                        input.UserId, token);

                    _badges.Reconcile(
                        granted, reputation, granted.HasBadge(BadgeType.Moderator), now);
                }

                // Refused on the spot, it is sent to nobody. The journey says what a reviewer's refusal says, and why.
                var isRefused = verification.Status == VerificationStatus.Rejected;
                var entry = isRefused
                    ? TrustEventTypes.VerificationRejected
                    : TrustEventTypes.VerificationSubmitted;

                await _timeline.AddAsync(
                    TrustEvent.Record(
                        input.UserId,
                        entry,
                        $"{Humanize(input.Type)} verification {(isRefused ? "declined" : "submitted")}",
                        now,
                        isRefused ? verification.RejectionDetails : WhatWasSent(verification),
                        TrustEventTypes.IconFor(entry),
                        input.TargetCountry),
                    token);

                await _unitOfWork.SaveChangesAsync(token);

                TrustTelemetrySource.VerificationsSubmitted.Add(
                    1,
                    new KeyValuePair<string, object?>("type", input.Type.ToString()),
                    new KeyValuePair<string, object?>(
                        "subject", input.SubjectType ?? TrustSubmissionDefaults.MemberSubject),
                    new KeyValuePair<string, object?>(
                        "source", input.RequestedBy ?? TrustSubmissionDefaults.SelfServiceSource));

                return Result.Success(verification);
            },
            cancellationToken);
    }

    /// <summary>
    /// The name a check is about (24 Dec 2026): the one on the page it was sent for, and on a check of who somebody is,
    /// what they are called on their account. A reviewer holds that one beside the passport.
    /// </summary>
    private async Task<string?> NameAsync(VerificationSubmissionInput input, CancellationToken cancellationToken)
    {
        if (input.Type != VerificationType.Identity || input.SubjectType is not null)
        {
            return input.SubjectName;
        }

        var members = await _members.ResolveAsync([input.UserId], cancellationToken);

        return members.TryGetValue(input.UserId.Value, out var member) ? member.DisplayName : null;
    }

    /// <summary>What the journey says of a check that is with the reviewers. Nobody sends a document for a name.</summary>
    private static string WhatWasSent(VerificationRequest check) => check.Documents.Count == 0
        ? "It was sent for compliance review."
        : "Your documents were sent for compliance review.";

    private async Task<Result<VerificationRequest>> TakeAnswerAsync(
        VerificationSubmissionInput input,
        VerificationRequest waiting,
        IVerificationTypeHandler handler,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var form = Complete(input, waiting);
        var name = await NameAsync(input, cancellationToken);

        // Tried on a copy, because whatever is written on the check itself is saved with the next thing that is. What
        // the person sent before counts towards what the kind needs, and not against it: a first document that has run
        // out since is what the new one is for.
        var copy = Describe(VerificationRequest.Open(input.UserId, input.Type, now));
        Fill(copy, form with { Documents = [.. StillStanding(waiting), .. form.Documents] }, now);

        var problems = handler.Validate(copy);

        if (problems.Count > 0)
        {
            return Unfit(problems);
        }

        if (handler.Evaluate(copy, now) is { Kind: AutomaticDecisionKind.Reject, Details: var refusal })
        {
            return Unfit([refusal ?? TrustErrors.DocumentExpired.Description]);
        }

        if (!await _files.KeepAsync(waiting, copy, cancellationToken))
        {
            return Result.Failure<VerificationRequest>(TrustErrors.DocumentNotFound);
        }

        Fill(waiting, form, now);
        Describe(waiting).Answer(input.SupportingNotes, now, handler.ReviewSla);

        await _timeline.AddAsync(
            TrustEvent.Record(
                input.UserId,
                TrustEventTypes.VerificationSubmitted,
                $"{Humanize(input.Type)} verification updated",
                now,
                "What you added was sent for compliance review.",
                TrustEventTypes.IconFor(TrustEventTypes.VerificationSubmitted),
                waiting.TargetCountry),
            cancellationToken);

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        TrustTelemetrySource.VerificationsAnswered.Add(
            1,
            new KeyValuePair<string, object?>("type", input.Type.ToString()),
            new KeyValuePair<string, object?>(
                "source", input.RequestedBy ?? TrustSubmissionDefaults.SelfServiceSource));

        return Result.Success(waiting);

        // A name, or a registered one, may be what the reviewer asked about. They go by it as it is now (24 Dec 2026).
        VerificationRequest Describe(VerificationRequest check) => check.WithSubject(
            waiting.SubjectType,
            waiting.SubjectId,
            waiting.CorrelationId,
            waiting.RequestedBy,
            input.Metadata ?? waiting.SubmissionMetadata,
            name ?? waiting.SubjectName);
    }

    /// <summary>Writes what a form says on a check.</summary>
    private static void Fill(
        VerificationRequest verification, VerificationSubmissionInput form, DateTimeOffset now)
    {
        if (!string.IsNullOrWhiteSpace(form.Nationality) && !string.IsNullOrWhiteSpace(form.ResidenceCountry))
        {
            verification.WithDiasporaClaim(form.Nationality, form.ResidenceCountry);
        }

        if (!string.IsNullOrWhiteSpace(form.TargetCountry))
        {
            verification.WithResidencyClaim(form.TargetCountry, form.ArrivalDate, form.ExpertiseAreas);
        }

        verification.WithNotes(form.SupportingNotes).WithSelfie(form.SelfieReference);

        foreach (var submission in form.Documents)
        {
            verification
                .AttachDocument(submission.DocumentType, submission.StorageKey, now)
                .WithFileMetadata(submission.FileName, submission.ContentType, submission.SizeInBytes)
                .WithDocumentDetails(
                    submission.DocumentNumber,
                    submission.IssuingCountry,
                    submission.IssuedOn,
                    submission.ExpiresOn);
        }

        foreach (var evidence in form.Evidence)
        {
            verification.AttachMediaEvidence(evidence.MediaId, evidence.DocumentType, now);
        }
    }

    /// <summary>
    /// An answer with everything it leaves out filled in from the check, and without the documents the check has
    /// already. The words stay those of the first form: an answer's own go into the history, beside the question.
    /// </summary>
    private static VerificationSubmissionInput Complete(
        VerificationSubmissionInput form, VerificationRequest check)
    {
        return form with
        {
            Nationality = Either(form.Nationality, check.Nationality),
            ResidenceCountry = Either(form.ResidenceCountry, check.ResidenceCountry),
            TargetCountry = Either(form.TargetCountry, check.TargetCountry),
            ArrivalDate = form.ArrivalDate ?? check.ArrivalDate,
            ExpertiseAreas = form.ExpertiseAreas is { Count: > 0 } areas ? areas : [.. check.ExpertiseAreas],
            SelfieReference = Either(form.SelfieReference, check.SelfieStorageKey),
            SupportingNotes = check.SupportingNotes,
            Documents = [.. form.Documents.Where(document => !check.HasFile(document.StorageKey))]
        };

        static string? Either(string? said, string? known) => string.IsNullOrWhiteSpace(said) ? known : said;
    }

    /// <summary>The documents of a check that nothing has replaced, by kind alone.</summary>
    private static IEnumerable<Verifications.DocumentSubmission> StillStanding(VerificationRequest check) =>
        check.Documents
            .Where(document => document.Status != VerificationDocumentStatus.Superseded)
            .Select(document => new Verifications.DocumentSubmission
            {
                DocumentType = document.DocumentType,
                StorageKey = document.StorageKey
            });

    private static Result<VerificationRequest> Unfit(IEnumerable<string> problems) =>
        Result.Failure<VerificationRequest>(
            Error.Validation(TrustErrorCodes.VerificationTypeUnsupported, string.Join(" ", problems)));

    /// <summary>
    /// Gives the type's rule a chance to decide without a human. Most defer.
    /// <para>
    /// Automatic <em>rejection</em> always applies: an expired document or a nationality that
    /// matches the country of residence are facts, not judgements, and queuing them wastes a
    /// reviewer on a foregone conclusion. Automatic <em>approval</em> is gated on the handler
    /// opting in, because a type that unlocks publishing must never have a path to a grant that
    /// no human ever looked at.
    /// </para>
    /// </summary>
    private static void ApplyAutomaticDecision(
        IVerificationTypeHandler handler, VerificationRequest verification, DateTimeOffset now)
    {
        var decision = handler.Evaluate(verification, now);

        switch (decision.Kind)
        {
            case AutomaticDecisionKind.Approve when handler.SupportsAutomaticApproval:
                verification.AutoApprove(
                    decision.RuleName,
                    decision.Details,
                    now,
                    handler.GrantLifetime is { } lifetime ? now.Add(lifetime) : null);
                break;

            case AutomaticDecisionKind.Reject:
                verification.AutoReject(
                    decision.RuleName,
                    decision.Reason ?? VerificationRejectionReason.INVALID_DOCUMENT,
                    decision.Details,
                    now);
                break;
        }
    }

    /// <summary>"CommunityGuide" reads better to a member as "Community Guide".</summary>
    private static string Humanize(VerificationType type) =>
        System.Text.RegularExpressions.Regex.Replace(
            type.ToString(), "(?<!^)([A-Z])", " $1");
}

/// <summary>Telemetry dimension values for submissions that name no subject or module.</summary>
public static class TrustSubmissionDefaults
{
    /// <summary>The subject dimension for a member verifying themselves.</summary>
    public const string MemberSubject = "Member";

    /// <summary>The source dimension for a member's own submission through the HTTP route.</summary>
    public const string SelfServiceSource = "self-service";
}

/// <summary>
/// Everything the submission workflow needs, from whichever caller supplied it.
/// <para>
/// Trust's own types rather than the published contract's: this is the inside of the module, and
/// the mapping from <c>TrustVerificationSubmissionRequest</c> happens once, at the edge, where a
/// bad type name becomes a refusal instead of an exception.
/// </para>
/// </summary>
public sealed record VerificationSubmissionInput
{
    public required UserId UserId { get; init; }

    public required VerificationType Type { get; init; }

    /// <summary>
    /// Who is asking. Required, so that a new way in has to say. <see cref="RequestedBy"/> is only a name for
    /// the reviewer to read.
    /// </summary>
    public required VerificationAsker AskedBy { get; init; }

    public string? Nationality { get; init; }

    public string? ResidenceCountry { get; init; }

    public string? TargetCountry { get; init; }

    public DateOnly? ArrivalDate { get; init; }

    public string? SupportingNotes { get; init; }

    public string? SelfieReference { get; init; }

    public IReadOnlyList<string>? ExpertiseAreas { get; init; }

    /// <summary>Directly uploaded evidence, from the member's own wizard.</summary>
    public IReadOnlyList<Verifications.DocumentSubmission> Documents { get; init; } = [];

    /// <summary>Evidence held by Media, from a module's submission. References, never URLs.</summary>
    public IReadOnlyList<MediaEvidence> Evidence { get; init; } = [];

    /// <summary>Null means the member is the subject — every pre-B3.0.2 submission.</summary>
    public string? SubjectType { get; init; }

    public Guid? SubjectId { get; init; }

    /// <summary>The name the page shows. Nobody sends their own: that is read from their account.</summary>
    public string? SubjectName { get; init; }

    public Guid? CorrelationId { get; init; }

    public string? RequestedBy { get; init; }

    public string? Metadata { get; init; }
}

/// <summary>
/// One Media reference offered as evidence, with the type the submitting module says it is.
/// <para>
/// Trust's own enum rather than the contract's string: the translation happens once, at the
/// edge, so an unrecognised type name becomes a refusal there instead of an exception here.
/// </para>
/// </summary>
public readonly record struct MediaEvidence(Guid MediaId, VerificationDocumentType DocumentType);
