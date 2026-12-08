using System.Net;
using System.Text.Json;
using Diaspora.Contracts.Identity.V1.Events;
using Diaspora.Contracts.Identity.V1.Requests;
using Diaspora.Contracts.Identity.V1.Responses;
using Diaspora.Domain.Identity.Repositories;
using Diaspora.Domain.Identity.Users;
using Diaspora.Domain.Identity.Verification;
using Diaspora.IntegrationTests.Common;
using Diaspora.Persistence;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Diaspora.IntegrationTests.Identity;

/// <summary>
/// Signing in after wrong passwords, as a caller and as the member see it.
/// <para>
/// <b>7 Dec 2026.</b> Three defects were measured against the code that was live then. A lockout
/// answered the right password with 429 and a wrong one with 401, so it told whoever was guessing
/// the moment they had it. It failed every token the member already held, and the next refresh
/// revoked the session. And nobody was told.
/// </para>
/// <para>
/// <b>8 Dec 2026: it counts down like a phone.</b> Each wrong password says how many tries are left;
/// the last one pauses signing in, and every wrong password after a pause ends pauses it again for
/// longer. An address with no account counts down and pauses exactly the same way.
/// </para>
/// <para>
/// This suite runs with <c>Identity:Lockout:MaxFailedAttempts</c> at three, where production runs
/// five; the pauses are the defaults, 1, 5 and 15 minutes, then an hour.
/// </para>
/// </summary>
[Collection(IdentityCollection.Name)]
public class SignInLockoutTests : PooledIdentityTestBase
{
    private const string Wrong = "Wrong-Password-1";
    private const string NewPassword = "Different-Mule-Cabinet-3";

    private const string WrongDetails = "Those sign-in details are not right.";
    private const string PausedCode = "Identity.User.SignInPaused";

    public SignInLockoutTests(CustomWebApplicationFactory factory) : base(factory) { }

    /// <summary>
    /// <b>Each wrong password says how many tries are left, and the last one pauses signing in</b>
    /// with a 429 the app counts down from its <c>Retry-After</c>.
    /// </summary>
    [Fact]
    public async Task Each_wrong_password_says_how_many_tries_are_left_and_the_last_pauses_signing_in()
    {
        var (phone, _) = await RegisterAndVerifyAsync();

        var answers = new List<Refusal>();
        for (var i = 0; i < 3; i++)
        {
            answers.Add(await RefusalOfAsync(await SignInAsync(EmailFor(phone), Wrong)));
        }

        answers.Should().Equal(
            new Refusal(HttpStatusCode.Unauthorized, "Identity.User.InvalidCredentials", WrongDetails, 2, null, null),
            new Refusal(HttpStatusCode.Unauthorized, "Identity.User.InvalidCredentials", WrongDetails, 1, null, null),
            new Refusal(HttpStatusCode.TooManyRequests, PausedCode, "Too many attempts. Try again in 1 minute.", null, 60, 60));
    }

    /// <summary>
    /// <b>During a pause the right password gets the answer a wrong one does</b>, because no password
    /// is checked: the 429 is the same, and so is the wait.
    /// </summary>
    [Fact]
    public async Task During_a_pause_the_right_password_gets_the_answer_a_wrong_one_does()
    {
        var (phone, _) = await RegisterAndVerifyAsync();

        for (var i = 0; i < 3; i++)
        {
            await SignInAsync(EmailFor(phone), Wrong);
        }

        var wrong = await RefusalOfAsync(await SignInAsync(EmailFor(phone), "Wrong-Password-2"));
        var right = await RefusalOfAsync(await SignInAsync(EmailFor(phone), ValidPassword));

        foreach (var answer in new[] { wrong, right })
        {
            answer.Status.Should().Be(HttpStatusCode.TooManyRequests);
            answer.Code.Should().Be(PausedCode);
            answer.Detail.Should().Be("Too many attempts. Try again in 1 minute.");
            answer.RetryAfterHeader.Should().BeInRange(1, 60, "the pause is not extended by what is tried during it");
        }
    }

    /// <summary>
    /// <b>An address with no account counts down and pauses exactly as a wrong password does</b>, so
    /// neither the number of tries left nor the pause says whether an account exists.
    /// </summary>
    [Fact]
    public async Task An_address_with_no_account_counts_down_and_pauses_the_same_way()
    {
        var (phone, _) = await RegisterAndVerifyAsync();
        var nobody = EmailFor(NextPhoneNumber());

        var registered = new List<Refusal>();
        var unknown = new List<Refusal>();

        for (var i = 0; i < 4; i++)
        {
            registered.Add(await RefusalOfAsync(await SignInAsync(EmailFor(phone), Wrong)));
            unknown.Add(await RefusalOfAsync(await SignInAsync(nobody, Wrong)));
        }

        unknown.Select(Comparable).Should().Equal(registered.Select(Comparable));
        unknown[2].Status.Should().Be(HttpStatusCode.TooManyRequests, "the third pauses, as for an account");
    }

    /// <summary>
    /// <b>Every wrong password after a pause ends pauses it again, for longer</b>: 1 minute, then 5,
    /// then 15, then an hour, and the hour repeats. The pause is ended here by moving its end into
    /// the past, which is what the clock would do.
    /// </summary>
    [Fact]
    public async Task Each_pause_after_the_first_is_longer_and_the_last_repeats()
    {
        var (phone, auth) = await RegisterAndVerifyAsync();

        Refusal last = default!;
        for (var i = 0; i < 3; i++)
        {
            last = await RefusalOfAsync(await SignInAsync(EmailFor(phone), Wrong));
        }

        var waits = new List<int?> { last.RetryAfterHeader };

        for (var i = 0; i < 4; i++)
        {
            await EndThePauseAsync(auth.User.Id);
            last = await RefusalOfAsync(await SignInAsync(EmailFor(phone), Wrong));

            last.Status.Should().Be(HttpStatusCode.TooManyRequests, "after a pause, one wrong password pauses again");
            waits.Add(last.RetryAfterHeader);
        }

        waits.Should().Equal(60, 300, 900, 3600, 3600);
        last.Detail.Should().Be("Too many attempts. Try again in 60 minutes.");
    }

    /// <summary>
    /// <b>The right password after a pause signs in, and the count starts again</b>: the next wrong
    /// password has every try but one left, not another pause.
    /// </summary>
    [Fact]
    public async Task After_a_pause_the_right_password_signs_in_and_the_count_starts_again()
    {
        var (phone, auth) = await RegisterAndVerifyAsync();

        for (var i = 0; i < 3; i++)
        {
            await SignInAsync(EmailFor(phone), Wrong);
        }

        await EndThePauseAsync(auth.User.Id);

        var signIn = await SignInAsync(EmailFor(phone), ValidPassword);
        signIn.StatusCode.Should().Be(HttpStatusCode.OK, await signIn.Content.ReadAsStringAsync());

        var next = await RefusalOfAsync(await SignInAsync(EmailFor(phone), Wrong));
        next.Status.Should().Be(HttpStatusCode.Unauthorized);
        next.AttemptsRemaining.Should().Be(2);
    }

    /// <summary>
    /// <b>A pause leaves a session that is already open alone.</b> The token keeps working, a refresh
    /// succeeds, and the session row is not revoked.
    /// </summary>
    [Fact]
    public async Task A_lockout_leaves_a_signed_in_session_working()
    {
        var (phone, auth) = await RegisterAndVerifyAsync();

        for (var i = 0; i < 3; i++)
        {
            await SignInAsync(EmailFor(phone), Wrong);
        }

        (await SignInAsync(EmailFor(phone), ValidPassword)).StatusCode.Should().Be(
            HttpStatusCode.TooManyRequests, "sign-in is paused");

        Api.Authenticate(auth.Tokens.AccessToken);
        var me = await Api.GetCurrentUserAsync();
        Api.ClearAuthentication();

        me.StatusCode.Should().Be(HttpStatusCode.OK, "a pause stops new sign-ins, not open sessions");

        var refresh = await Api.RefreshAsync(auth.Tokens.RefreshToken);
        refresh.StatusCode.Should().Be(HttpStatusCode.OK, await refresh.Content.ReadAsStringAsync());

        using var scope = Factory.Services.CreateScope();
        var session = await scope.ServiceProvider.GetRequiredService<IUserSessionRepository>()
            .GetByIdAsync(SessionId.From(auth.SessionId));

        session.Should().NotBeNull();
        session!.RevokedAt.Should().BeNull("the refresh that met a lockout used to revoke the session");
    }

    /// <summary>
    /// <b>The owner is told, once per pause.</b> The wrong password that starts it publishes one
    /// event; the passwords tried during it publish nothing; and the notice reaches the member's
    /// security inbox, on the session the pause no longer ends.
    /// </summary>
    [Fact]
    public async Task A_lockout_is_announced_to_the_owner_once()
    {
        var (phone, auth) = await RegisterAndVerifyAsync();
        var member = auth.User.Id.ToString();

        for (var i = 0; i < 3; i++)
        {
            await SignInAsync(EmailFor(phone), Wrong);
        }

        // Tried during the pause: neither is recorded, so neither is announced.
        await SignInAsync(EmailFor(phone), Wrong);
        await SignInAsync(EmailFor(phone), ValidPassword);

        var announced = (await Factory.PendingOutboxAsync(
                typeof(UserSignInPausedIntegrationEvent).FullName, limit: 500))
            .Where(message => message.Payload.Contains(member, StringComparison.OrdinalIgnoreCase))
            .ToList();

        announced.Should().ContainSingle("one pause is one announcement, however many guesses follow");

        await Factory.DrainOutboxAsync();

        Api.Authenticate(auth.Tokens.AccessToken);
        var notices = await SecurityInboxAsync();
        Api.ClearAuthentication();

        var notice = notices.Should().ContainSingle(item => item.Title == "Signing in to your account is paused").Subject;
        notice.Body.Should().Contain("3 times in a row").And.Contain("paused for 1 minute");
    }

    /// <summary>
    /// <b>A password reset ends a pause at once</b>, so a member who cannot wait has a way out that
    /// needs nobody's help.
    /// </summary>
    [Fact]
    public async Task A_password_reset_ends_a_lockout_at_once()
    {
        var (phone, _) = await RegisterAndVerifyAsync();

        for (var i = 0; i < 3; i++)
        {
            await SignInAsync(EmailFor(phone), Wrong);
        }

        (await SignInAsync(EmailFor(phone), ValidPassword)).StatusCode.Should().Be(HttpStatusCode.TooManyRequests);

        (await Api.ForgotPasswordAsync(EmailFor(phone))).StatusCode.Should().Be(HttpStatusCode.OK);
        var code = Factory.OtpCodes.LatestFor(phone, OtpPurpose.PasswordReset);

        var reset = await Api.ResetPasswordAsync(new ResetPasswordRequest
        {
            Email = EmailFor(phone),
            Code = code,
            NewPassword = NewPassword
        });
        reset.StatusCode.Should().Be(HttpStatusCode.OK, await reset.Content.ReadAsStringAsync());

        var signIn = await SignInAsync(EmailFor(phone), NewPassword);

        signIn.StatusCode.Should().Be(HttpStatusCode.OK, await signIn.Content.ReadAsStringAsync());
        (await IdentityApiClient.ReadDataAsync<AuthenticationResponse>(signIn)).SessionId.Should().NotBeEmpty();
    }

    private Task<HttpResponseMessage> SignInAsync(string email, string password) =>
        Api.LoginAsync(new LoginRequest { Email = email, Password = password });

    /// <summary>
    /// Ends the member's current pause, as the clock would: its end moves one second into the past.
    /// The run of wrong passwords is untouched, so the next one escalates.
    /// </summary>
    private async Task EndThePauseAsync(Guid member)
    {
        using var scope = Factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<DiasporaDbContext>();
        var id = UserId.From(member);

        var user = await context.Set<User>().FirstAsync(candidate => candidate.Id == id);
        context.Entry(user).Reference(candidate => candidate.Security).TargetEntry!
            .Property(nameof(UserSecurityProfile.LockoutEndsAt)).CurrentValue = DateTimeOffset.UtcNow.AddSeconds(-1);

        await context.SaveChangesAsync();
    }

    /// <summary>A refusal as the app reads it: the status, the problem's members and the header.</summary>
    private sealed record Refusal(
        HttpStatusCode Status, string Code, string Detail, int? AttemptsRemaining, int? RetryAfter, int? RetryAfterHeader);

    /// <summary>What may not differ between an unknown address and a wrong password.</summary>
    private static object Comparable(Refusal refusal) =>
        (refusal.Status, refusal.Code, refusal.Detail, refusal.AttemptsRemaining, refusal.RetryAfter is not null);

    private static async Task<Refusal> RefusalOfAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = document.RootElement;

        return new Refusal(
            response.StatusCode,
            root.TryGetProperty("code", out var code) ? code.GetString() ?? string.Empty : string.Empty,
            root.TryGetProperty("detail", out var detail) ? detail.GetString() ?? string.Empty : string.Empty,
            root.TryGetProperty("attemptsRemaining", out var left) ? left.GetInt32() : null,
            root.TryGetProperty("retryAfter", out var wait) ? wait.GetInt32() : null,
            response.Headers.RetryAfter?.Delta is { } delta ? (int)delta.TotalSeconds : null);
    }

    /// <summary>The caller's security notices, as rendered.</summary>
    private async Task<List<(string Title, string Body)>> SecurityInboxAsync()
    {
        var response = await HttpClient.GetAsync(
            new Uri("/api/v1/notifications?category=security&limit=50", UriKind.Relative));
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var notices = new List<(string Title, string Body)>();
        Collect(document.RootElement, notices);

        return notices;
    }

    private static void Collect(JsonElement element, List<(string Title, string Body)> into)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                if (element.TryGetProperty("title", out var title) && element.TryGetProperty("body", out var body))
                {
                    into.Add((title.GetString() ?? string.Empty, body.GetString() ?? string.Empty));
                    return;
                }

                foreach (var property in element.EnumerateObject())
                {
                    Collect(property.Value, into);
                }

                break;

            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    Collect(item, into);
                }

                break;
        }
    }
}
