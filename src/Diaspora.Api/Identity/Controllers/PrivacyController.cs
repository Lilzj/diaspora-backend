using Diaspora.Api.Common;
using Diaspora.Api.RateLimiting;
using Diaspora.Application.Identity.Commands.Privacy;
using Diaspora.Contracts.Identity.V1.Requests;
using Diaspora.Contracts.Identity.V1.Responses;
using Diaspora.Platform.Http;
using Diaspora.Platform.Operations.Privacy;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Diaspora.Api.Identity.Controllers;

/// <summary>
/// The two subject rights a member can exercise on themselves: take their data out, and leave.
/// Leaving takes a wait, during which the account is hidden and signing in keeps it (21 Dec 2026).
/// Beside them, which Terms and which Privacy Policy the member agreed to (23 Dec 2026).
/// <para>
/// <b>Why these are here and not on a module.</b> Neither belongs to any one module — both fan out
/// across all of them through <see cref="IDataExportProvider"/> and
/// <see cref="IDataErasureProvider"/> — and both are about the account rather than about anything the
/// account did. That puts them alongside <c>AuthController</c>, which owns the same subject.
/// </para>
/// <para>
/// <b>The staff-facing half already existed.</b> <c>GET /platform/operations/privacy-audit</c> reports
/// which modules can export and erase and which cannot; this is the member-facing side of the same
/// seam. The audit is what tells an operator whether the answers below are complete, and the
/// responses carry the same information so the member is told too.
/// </para>
/// </summary>
[ApiController]
[Route(ApiEndpoints.BaseUrl + "/privacy")]
[Authorize]
[EnableRateLimiting(RateLimitingRegistration.AuthenticatedPolicy)]
public sealed class PrivacyController : ApiController
{
    private readonly ISender _sender;

    public PrivacyController(ISender sender)
    {
        ArgumentNullException.ThrowIfNull(sender);
        _sender = sender;
    }

    /// <summary>
    /// Everything this platform holds that the member gave it.
    /// <para>
    /// Returned inline rather than as a generated file for download. The client renders it, saves it
    /// or shares it — which keeps the platform out of the business of hosting a document containing a
    /// member's private messages at a URL, however short-lived that URL would be.
    /// </para>
    /// <para>
    /// The response names the modules that could not contribute, so a member reading it can tell the
    /// difference between "Diaspora holds nothing else about me" and "this export is incomplete".
    /// </para>
    /// </summary>
    [HttpGet("export")]
    [ProducesResponseType<ApiResponse<PersonalDataExport>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> ExportAsync(CancellationToken cancellationToken) =>
        HandleResult(await _sender.Send(new ExportMyDataQuery(), cancellationToken));

    /// <summary>
    /// What the member agreed to, and the versions there are to ask them about.
    /// <para>
    /// To be read after signing in and when the app opens with a session. <c>waiting</c> is empty while there are
    /// only drafts. Nothing is refused to a member who has not agreed: asking is all that follows from it.
    /// </para>
    /// </summary>
    [HttpGet("agreements")]
    [ProducesResponseType<ApiResponse<AgreementsResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> AgreementsAsync(CancellationToken cancellationToken) =>
        HandleResult(await _sender.Send(new GetMyAgreementsQuery(), cancellationToken));

    /// <summary>
    /// Records that the member agrees to a text they were shown, and answers with what is still waiting.
    /// <para>
    /// Refused with 409 <c>Identity.Agreements.TextHasChanged</c> when that version is not the one that applies.
    /// Read this address again: <c>waiting</c> names the version that does, while the public list may still come
    /// from a cache. Agreeing twice is one record, with the date of the first.
    /// </para>
    /// </summary>
    [HttpPost("agreements")]
    [ProducesResponseType<ApiResponse<AgreementsResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> AgreeAsync(
        [FromBody] AgreeToLegalDocumentRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        return HandleResult(await _sender.Send(
            new AgreeToLegalDocumentCommand(request.Document, request.Version), cancellationToken));
    }

    /// <summary>
    /// What deleting this account would do, module by module, how long the wait before the erasure is,
    /// and what must be settled first. Changes nothing.
    /// <para>
    /// Offered before the request because a member is entitled to know what "delete my account" means
    /// here before choosing it — including that some things are kept, and why, and that reward points
    /// and promotional credit are given up.
    /// </para>
    /// <para>
    /// <c>canRequest</c> is false while something must be settled first, and <c>blockers</c> says what:
    /// money the member could still take out, or a group other members belong to. The receipt's fields
    /// keep their names, beside <c>waitDays</c> and <c>wouldBeDeletedOn</c>.
    /// </para>
    /// </summary>
    [HttpGet("deletion/preview")]
    [ProducesResponseType<ApiResponse<AccountDeletionPreview>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> PreviewDeletionAsync(CancellationToken cancellationToken) =>
        HandleResult(await _sender.Send(new PreviewMyAccountDeletionQuery(), cancellationToken));

    /// <summary>
    /// Asks for the account to be deleted. It is hidden and signed out everywhere at once, and erased
    /// when the wait ends (thirty days unless the deployment says otherwise). Signing in before then
    /// cancels the deletion.
    /// <para>
    /// Requires the member's current password and the literal confirmation word. A bearer token on an
    /// unlocked phone is enough to reach this endpoint; it is not enough to use it. Five wrong passwords
    /// in fifteen minutes are answered with 429 and a <c>Retry-After</c>.
    /// </para>
    /// <para>
    /// Refused with 409 <c>Identity.Account.DeletionBlocked</c> while something must be settled first;
    /// the problem's <c>blockers</c> member lists each one, as the preview does. The response names the
    /// day the account will be erased, in words and as a timestamp.
    /// </para>
    /// </summary>
    [HttpPost("deletion")]
    [ProducesResponseType<ApiResponse<AccountDeletionSchedule>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> DeleteAsync(
        [FromBody] DeleteMyAccountRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        return HandleResult(await _sender.Send(
            new DeleteMyAccountCommand(request.CurrentPassword, request.Confirmation),
            cancellationToken));
    }
}

/// <summary>The body of an account deletion request.</summary>
/// <param name="CurrentPassword">The member's current password, re-entered.</param>
/// <param name="Confirmation">The literal word <c>DELETE</c>.</param>
public sealed record DeleteMyAccountRequest(string CurrentPassword, string Confirmation);
