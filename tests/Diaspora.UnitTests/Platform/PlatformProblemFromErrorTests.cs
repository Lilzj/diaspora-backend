using Diaspora.Platform.Http;
using Diaspora.SharedKernel.Results;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace Diaspora.UnitTests.Platform;

/// <summary>
/// A handler's error, as the problem document the API sends (8 Dec 2026): its details become
/// extension members, and a wait becomes a <c>Retry-After</c> header the app counts down.
/// </summary>
public class PlatformProblemFromErrorTests
{
    [Fact]
    public void Each_detail_becomes_a_member_of_the_problem()
    {
        var context = new DefaultHttpContext();
        var error = Error.Unauthorized("Identity.User.InvalidCredentials", "Those sign-in details are not right.")
            .WithDetail("attemptsRemaining", 4);

        var problem = PlatformProblem.FromError(context, StatusCodes.Status401Unauthorized, "Unauthorized", error);

        problem.Status.Should().Be(StatusCodes.Status401Unauthorized);
        problem.Detail.Should().Be("Those sign-in details are not right.");
        problem.Extensions["code"].Should().Be("Identity.User.InvalidCredentials");
        problem.Extensions["attemptsRemaining"].Should().Be(4);
        context.Response.Headers.RetryAfter.Should().BeEmpty("a count of tries is not a wait");
    }

    [Fact]
    public void A_wait_becomes_a_retry_after_header_as_well_as_a_member()
    {
        var context = new DefaultHttpContext();
        var error = Error.RateLimited("Identity.User.SignInPaused", "Too many attempts. Try again in 5 minutes.")
            .WithRetryAfter(TimeSpan.FromMinutes(5));

        var problem = PlatformProblem.FromError(context, StatusCodes.Status429TooManyRequests, "Too many requests", error);

        problem.Extensions[Error.RetryAfterDetail].Should().Be(300);
        context.Response.Headers.RetryAfter.ToString().Should().Be("300");
    }

    /// <summary>A detail may not overwrite what every problem carries, or a caller could be told the wrong code.</summary>
    [Fact]
    public void A_detail_named_like_a_standard_member_does_not_replace_it()
    {
        var context = new DefaultHttpContext();
        var error = Error.Conflict("Test.Conflict", "Conflict.").WithDetail("code", "Something.Else");

        var problem = PlatformProblem.FromError(context, StatusCodes.Status409Conflict, "Conflict", error);

        problem.Extensions["code"].Should().Be("Test.Conflict");
    }

    [Fact]
    public void An_error_without_details_makes_the_problem_it_always_did()
    {
        var context = new DefaultHttpContext();
        var error = Error.NotFound("Test.Missing", "Missing.");

        var problem = PlatformProblem.FromError(context, StatusCodes.Status404NotFound, "Not found", error);

        problem.Extensions.Keys.Should().BeEquivalentTo("code", "correlationId", "traceId", "timestamp");
        context.Response.Headers.RetryAfter.Should().BeEmpty();
    }
}
