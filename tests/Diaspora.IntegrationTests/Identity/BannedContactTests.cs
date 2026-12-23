using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Diaspora.Application.Identity.Abstractions;
using Diaspora.Contracts.Identity.V1.Requests;
using Diaspora.Contracts.Identity.V1.Responses;
using Diaspora.Domain.Identity.Erasure;
using Diaspora.Domain.Identity.Users;
using Diaspora.Domain.Identity.Verification;
using Diaspora.Infrastructure.Identity.Hosting;
using Diaspora.IntegrationTests.Common;
using Diaspora.Persistence.Identity;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.SharedKernel.Identity;
using Diaspora.SharedKernel.ValueObjects;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Diaspora.IntegrationTests.Identity;

/// <summary>
/// Somebody who was suspended when they deleted their account does not come back with the same address or number for
/// twelve months (owner's decision 6, 23 Dec 2026).
/// <para>
/// What is held is put in place here with the platform's own fingerprints, because the erasure that writes them needs a
/// PostgreSQL sequence. <see cref="ErasureFollowUpPostgresTests"/> has them written by the erasure.
/// </para>
/// </summary>
[Collection(IdentityCollection.Name)]
public sealed class BannedContactTests : PooledIdentityTestBase
{
    private const string Refusal =
        "We can't open an account with these details. Contact support if you think this is a mistake.";

    private const string PhoneChange = "/api/v1/auth/phone/change";

    private static readonly DateOnly Today = BannedContact.DayOf(DateTimeOffset.UtcNow);

    public BannedContactTests(CustomWebApplicationFactory factory) : base(factory) { }

    // ── Signing up ───────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Nobody_signs_up_with_an_address_or_a_number_that_is_held_however_it_is_written()
    {
        var held = NextPhoneNumber();
        await HoldAsync(EmailFor(held), held, Today.AddMonths(12));
        var spelled = $" {held[..4]} {held[4..6]}-{held[6..10]} {held[10..]} ";
        PhoneNumber.Create(spelled).Value.Should().Be(held);

        // The address in capitals with a number of their own, and the number in another spelling with an address of
        // their own. The answer does not say which of the two it was.
        await RefusedAsync(RegistrationFor(NextPhoneNumber()) with { Email = EmailFor(held).ToUpperInvariant() });
        await RefusedAsync(RegistrationFor(NextPhoneNumber()) with { PhoneNumber = spelled });

        (await UsersAsync(held)).Should().Be(0);
        await RegisterAsync();
    }

    /// <summary>
    /// The day counts, and not whether the row is still there. The pass that comes by once an hour clears it away.
    /// </summary>
    [Fact]
    public async Task From_the_day_it_ends_the_address_and_the_number_are_like_any_other()
    {
        var (over, still) = (NextPhoneNumber(), NextPhoneNumber());
        await HoldAsync(EmailFor(over), over, Today);
        await HoldAsync(EmailFor(still), still, Today.AddDays(1));

        await RegisterAsync(over);
        await RefusedAsync(RegistrationFor(still));

        await new ErasureFollowUpPass(
            Factory.Services.GetRequiredService<IServiceScopeFactory>(), NullLogger.Instance).RunOnceAsync();

        (await HeldAsync(over)).Should().Be(0);
        (await HeldAsync(still)).Should().Be(2, "its day is tomorrow");
        await RefusedAsync(RegistrationFor(still));
    }

    // ── On an account they have ──────────────────────────────────────────────────────────────

    /// <summary>
    /// Asking says nothing of it, as it says nothing of an address another account has. Whoever then presses the link
    /// has shown that the address is theirs, and is told.
    /// </summary>
    [Fact]
    public async Task A_member_cannot_move_to_an_address_that_is_held()
    {
        var (phone, member) = await SignedInAsync();
        var target = EmailFor(NextPhoneNumber());
        await HoldAsync(target, number: null, Today.AddMonths(12));

        using var asked = await HttpClient.PutAsJsonAsync("/api/v1/auth/email",
            new ChangeEmailRequest { Address = target.ToUpperInvariant(), CurrentPassword = ValidPassword });
        asked.StatusCode.Should().Be(HttpStatusCode.OK, await asked.Content.ReadAsStringAsync());

        using var form = new FormUrlEncodedContent([new("token", Factory.EmailChangeMail.LinkFor(target))]);
        using var pressed = await HttpClient.PostAsync("/email/change", form);
        WebUtility.HtmlDecode(await pressed.Content.ReadAsStringAsync()).Should()
            .Contain("We can't use this email address").And.Contain("Nothing was changed.");

        (await AccountAsync(member)).Email!.Value.Should().Be(EmailFor(phone));
    }

    [Fact]
    public async Task A_member_cannot_move_to_a_number_that_is_held()
    {
        var (phone, member) = await SignedInAsync();
        var target = NextPhoneNumber();
        await HoldAsync(address: null, target, Today.AddMonths(12));

        using var asked = await HttpClient.PostAsJsonAsync(
            PhoneChange, new ChangePhoneNumberRequest { PhoneNumber = target, CurrentPassword = ValidPassword });
        asked.StatusCode.Should().Be(HttpStatusCode.OK, await asked.Content.ReadAsStringAsync());

        using var confirmed = await HttpClient.PostAsJsonAsync($"{PhoneChange}/confirm", new ConfirmPhoneNumberChangeRequest
        {
            PhoneNumber = target,
            Code = Factory.OtpCodes.LatestFor(target, OtpPurpose.PhoneChange)
        });
        await SaysAsync(confirmed, HttpStatusCode.BadRequest,
            "We can't use this phone number. Contact support if you think this is a mistake.");

        (await AccountAsync(member)).PhoneNumber.Value.Should().Be(phone);
    }

    /// <summary>An account from before an address was asked for gets its first one from the profile.</summary>
    [Fact]
    public async Task An_account_without_an_address_cannot_be_given_one_that_is_held()
    {
        var (phone, member) = await SignedInAsync();
        await Factory.ChangeAsync(async db => db.Entry(await db.Set<User>().SingleAsync(user => user.Id == member))
            .Property(nameof(User.Email)).CurrentValue = null);
        await HoldAsync(EmailFor(phone), number: null, Today.AddMonths(12));

        using var refused = await Api.UpdateProfileAsync(Profile("Amara Okafor", EmailFor(phone).ToUpperInvariant()));
        await SaysAsync(refused, HttpStatusCode.BadRequest,
            "We can't use this email address. Contact support if you think this is a mistake.");
        (await AccountAsync(member)).Email.Should().BeNull();

        using var taken = await Api.UpdateProfileAsync(Profile("Amara Okafor", EmailFor(NextPhoneNumber())));
        taken.StatusCode.Should().Be(HttpStatusCode.OK, await taken.Content.ReadAsStringAsync());
    }

    /// <summary>
    /// What is refused is a new use. The app sends the whole profile back with every change, so somebody who had the
    /// address before must still be able to correct their name.
    /// </summary>
    [Fact]
    public async Task Whoever_has_the_address_already_keeps_it_and_can_go_on_changing_their_profile()
    {
        var (phone, member) = await SignedInAsync();
        await HoldAsync(EmailFor(phone), phone, Today.AddMonths(12));

        using var changed = await Api.UpdateProfileAsync(Profile("Amara Obi", EmailFor(phone)));
        changed.StatusCode.Should().Be(HttpStatusCode.OK, await changed.Content.ReadAsStringAsync());

        (await AccountAsync(member)).Should().Match<User>(user =>
            user.FullName.Value == "Amara Obi" && user.Email!.Value == EmailFor(phone));
    }

    // ── What is kept, and what is said about it ──────────────────────────────────────────────

    /// <summary>
    /// The list a member reads before they delete their account says it to those it is about. Everybody else would only
    /// wonder what they did.
    /// </summary>
    [Fact]
    public async Task The_list_before_a_deletion_says_it_to_whoever_is_suspended_or_closed_and_to_nobody_else()
    {
        const string both = "your email address and phone number, as a code nobody can turn back";
        const string what = " Until then, no new account can be opened with the same details.";
        const string twelveMonths = "Kept for 12 months, because your account is suspended, then deleted." + what;
        var now = DateTimeOffset.UtcNow;

        (await ListedAsync(user => user.Suspend("Scams.", null, now).IsSuccess.Should().BeTrue()))
            .Should().Be((both, 2, twelveMonths));
        (await ListedAsync(user => user.Suspend("Scams.", now.AddYears(3), now).IsSuccess.Should().BeTrue()))
            .Should().Be((both, 2, twelveMonths), "twelve months are the most");
        (await ListedAsync(user => user.Suspend("Spam.", now.AddDays(30), now).IsSuccess.Should().BeTrue()))
            .Should().Be((both, 2, "Kept until your suspension ends, then deleted." + what));
        (await ListedAsync(user => user.Disable("Scams.", now).IsSuccess.Should().BeTrue()))
            .Should().Be((both, 2, "Kept for 12 months, because your account was closed, then deleted." + what));

        // An address nobody has shown to be theirs may belong to somebody else, who would be the one kept out by it.
        (await ListedAsync(user => user.Suspend("Scams.", null, now), confirmAddress: false))
            .Should().Be(("your phone number, as a code nobody can turn back", 1, twelveMonths));

        (await ListedAsync(_ => { })).Should().BeNull();
        (await ListedAsync(user => user.Lock("Somebody else was in it.", now).IsSuccess.Should().BeTrue())).Should().BeNull(
            "a lock protects them from somebody else, and they did nothing");
    }

    /// <summary>
    /// A code, what it was made from, and a day. No account, no address and no number, and nothing with a time in it that
    /// would lead back to one.
    /// </summary>
    [Fact]
    public async Task What_is_kept_names_nobody()
    {
        var number = NextPhoneNumber();
        await HoldAsync(EmailFor(number), number, Today.AddMonths(12));

        await Factory.ReadAsync(async db =>
        {
            db.Model.FindEntityType(typeof(BannedContact))!.GetProperties()
                .Select(property => (property.Name, property.ClrType)).Should().BeEquivalentTo(
                [
                    (nameof(BannedContact.Fingerprint), typeof(string)),
                    (nameof(BannedContact.Kind), typeof(BannedContactKind)),
                    (nameof(BannedContact.EndsOn), typeof(DateOnly))
                ]);

            var codes = Codes(EmailFor(number), number);
            var held = await db.Set<BannedContact>().AsNoTracking()
                .Where(contact => codes.Contains(contact.Fingerprint)).ToListAsync();
            held.Should().HaveCount(2).And.OnlyContain(contact =>
                Regex.IsMatch(contact.Fingerprint, "^[0-9A-F]{64}$"));

            return true;
        });

        (await Factory.TablesHoldingAsync(number.TrimStart('+'))).Should().BeEmpty();
    }

    // ── Steps ────────────────────────────────────────────────────────────────────────────────

    /// <summary>Holds them until a day, with the same codes that an erasure writes.</summary>
    private Task HoldAsync(string? address, string? number, DateOnly until) =>
        Factory.ChangeAsync(db =>
        {
            foreach (var (code, kind) in Codes(address, number)
                         .Zip(address is null ? [BannedContactKind.Phone] : new[] { BannedContactKind.Email, BannedContactKind.Phone }))
            {
                db.Add(BannedContact.Until(code, kind, until));
            }

            return Task.CompletedTask;
        });

    private List<string> Codes(string? address, string? number)
    {
        var fingerprints = Factory.Services.GetRequiredService<IContactFingerprinter>();
        var codes = new List<string>();

        if (address is not null)
        {
            codes.Add(fingerprints.Of(EmailAddress.Create(address)));
        }

        if (number is not null)
        {
            codes.Add(fingerprints.Of(PhoneNumber.Create(number)));
        }

        return codes;
    }

    private Task<int> HeldAsync(string number)
    {
        var codes = Codes(EmailFor(number), number);

        return Factory.ReadAsync(db => db.Set<BannedContact>().CountAsync(contact => codes.Contains(contact.Fingerprint)));
    }

    private async Task RefusedAsync(RegisterRequest request)
    {
        using var response = await Api.RegisterAsync(request);

        await SaysAsync(response, HttpStatusCode.Forbidden, Refusal);
    }

    private static async Task SaysAsync(HttpResponseMessage response, HttpStatusCode status, string words)
    {
        var body = Regex.Unescape(await response.Content.ReadAsStringAsync());

        response.StatusCode.Should().Be(status, body);
        body.Should().Contain(words);
    }

    private async Task<(string Phone, UserId Member)> SignedInAsync()
    {
        var (phone, auth) = await RegisterAndVerifyAsync();
        Api.Authenticate(auth.Tokens.AccessToken);

        return (phone, UserId.From(auth.User.Id));
    }

    private static UpdateProfileRequest Profile(string name, string address) => new()
    {
        FullName = name,
        Nationality = "NG",
        CountryOfResidence = "CA",
        PreferredLanguage = "en",
        PreferredTimeZone = "UTC",
        Email = address
    };

    /// <summary>What the list before a deletion says about it, to a member something has happened to.</summary>
    private async Task<(string What, int Records, string? Reason)?> ListedAsync(
        Action<User> happened, bool confirmAddress = true)
    {
        var (_, auth) = await RegisterAndVerifyAsync();
        await Factory.ChangeAsync(async db =>
        {
            var user = await db.Set<User>().SingleAsync(candidate => candidate.Id == UserId.From(auth.User.Id));

            if (confirmAddress)
            {
                user.ConfirmEmailVerified(user.Email!, DateTimeOffset.UtcNow).IsSuccess.Should().BeTrue();
            }

            happened(user);
        });

        var line = (await Factory.PreviewModuleAsync(IdentityPrivacy.Module, auth.User.Id))
            .SingleOrDefault(result => result.Until == ErasureRetentionEnd.BanEnds);

        return line is null ? null : (line.DataSet, line.RecordsAffected, line.Reason);
    }

    private Task<int> UsersAsync(string number) =>
        Factory.ReadAsync(db => db.Set<User>().IgnoreQueryFilters()
            .CountAsync(user => user.PhoneNumber == PhoneNumber.Create(number)));

    private Task<User> AccountAsync(UserId member) =>
        Factory.ReadAsync(db => db.Set<User>().AsNoTracking().SingleAsync(user => user.Id == member));
}
