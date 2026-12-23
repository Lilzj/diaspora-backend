using Asp.Versioning;
using Diaspora.Api.Common;
using Diaspora.Application.Identity.Queries.Legal;
using Diaspora.Contracts.Identity.V1.Responses;
using Diaspora.Platform.Http;
using Diaspora.SharedKernel.Results;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Diaspora.Api.Identity.Controllers;

/// <summary>
/// The Terms and the Privacy Policy, for anybody (23 Dec 2026).
/// <para>
/// The platform serves the words so that what a member is recorded as having agreed to is what they were shown.
/// An app that carried its own copy could show one text and have another recorded.
/// </para>
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route(ApiEndpoints.BaseUrl + "/legal/documents")]
[AllowAnonymous]
[EnableRateLimiting(RateLimitPolicyNames.Anonymous)]
public sealed class LegalDocumentsController : ApiController
{
    /// <summary>Which version applies can change, so it is kept for minutes.</summary>
    private const string ForMinutes = "public, max-age=300";

    /// <summary>The words under a version never change, so they are kept for as long as anything is.</summary>
    private const string ForGood = "public, max-age=31536000, immutable";

    private readonly ISender _sender;

    public LegalDocumentsController(ISender sender)
    {
        ArgumentNullException.ThrowIfNull(sender);
        _sender = sender;
    }

    /// <summary>Which version of the Terms and of the Privacy Policy applies today, without the words.</summary>
    [HttpGet]
    [ProducesResponseType<ApiResponse<IReadOnlyList<LegalDocumentSummaryResponse>>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ListAsync(CancellationToken cancellationToken) =>
        Kept(await _sender.Send(new GetCurrentLegalDocumentsQuery(), cancellationToken), ForMinutes);

    /// <summary>One version of the Terms or of the Privacy Policy, word for word.</summary>
    /// <remarks>Earlier versions stay readable, so a member can look up what they once agreed to.</remarks>
    /// <param name="document"><c>terms</c> or <c>privacy</c>.</param>
    /// <param name="textVersion">
    /// A version from the list, or from the member's own record. Not called <c>version</c>, which is the API's own
    /// in every route here: two of them in one address, and the host does not start.
    /// </param>
    /// <param name="cancellationToken">Ends the request early.</param>
    [HttpGet("{document}/{textVersion}")]
    [ProducesResponseType<ApiResponse<LegalDocumentResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ReadAsync(
        string document, string textVersion, CancellationToken cancellationToken) =>
        Kept(await _sender.Send(new GetLegalDocumentQuery(document, textVersion), cancellationToken), ForGood);

    /// <summary>An answer a phone or a cache may keep. A refusal is not kept: the text may be there tomorrow.</summary>
    private IActionResult Kept<T>(Result<T> result, string howLong)
    {
        if (result.IsSuccess)
        {
            Response.Headers.CacheControl = howLong;
        }

        return HandleResult(result);
    }
}
