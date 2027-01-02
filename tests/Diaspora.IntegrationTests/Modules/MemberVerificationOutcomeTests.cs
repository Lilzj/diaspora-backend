using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.Contracts.Trust.V1.Submission;
using Diaspora.Domain.Identity.AccessStates;
using Diaspora.Domain.Identity.Users;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Financial.Domain.Accounts;
using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Location.Domain.Residency;
using Diaspora.Modules.Recommendations.Domain.Enums;
using Diaspora.Modules.Recommendations.Extensibility.Signals;
using Diaspora.Modules.Trust.Domain;
using Diaspora.Modules.Trust.Persistence;
using Diaspora.Persistence;
using Diaspora.SharedKernel.Identity;
using Diaspora.SharedKernel.Pagination;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// What one answer about a check does to the person who asked for it.
/// <para>
/// Until 22 Dec 2026 every withdrawal dropped them to limited access and restricted their money. A landlord
/// whose company check was withdrawn stopped being a verified member, although nobody had questioned who they
/// are, and so did somebody verified in two countries who lost one. Now only losing the last check about the
/// person does.
/// </para>
/// <para>
/// A refusal follows the same rule since 23 Dec 2026, and an approval verifies them wherever they stand, so
/// somebody who was dropped can be brought back by an approval that still stands.
/// </para>
/// <para>
/// Approving part of a check gives nothing until the rest is approved (the owner, 23 Dec 2026). Before that
/// every module answered for itself, so Trust called somebody verified and their money did not.
/// </para>
/// <para>
/// Every test reads the four places that hold an opinion about the person, because a fix to one of them leaves
/// somebody verified on one screen and not on the next.
/// </para>
/// </summary>
[Collection(AssortedCollection.Name)]
public sealed class MemberVerificationOutcomeTests : TrustOutcomeTestBase
{
    private static readonly Standing Verified = new(
        "Verified", TrustTier.Verified, FinancialAccountStatus.Active, "verified");

    private static readonly Standing Dropped = new(
        "LimitedAccess", TrustTier.Provisional, FinancialAccountStatus.Restricted, "unverified");

    public MemberVerificationOutcomeTests(CustomWebApplicationFactory factory) : base(factory) { }

    // ── A check on something they run ───────────────────────────────────

    [Theory]
    [InlineData("Business")]
    [InlineData("Organization")]
    public async Task Withdrawing_a_check_on_something_they_run_leaves_the_person_verified(string kind)
    {
        var person = await NewcomerAsync();
        await DecideAsync(await AskAboutThemselvesAsync(person), Approve);
        (await StandingAsync(person)).Should().Be(Verified, "the starting point");

        var check = await AskAboutSomethingTheyRunAsync(person, kind);
        await DecideAsync(check, Approve);
        await DecideAsync(check, Withdraw);

        (await StandingAsync(person)).Should().Be(Verified);
    }

    /// <summary>
    /// It is about a home or an item, so nothing that is known about its owner changes (24 Dec 2026): not for somebody
    /// nobody has checked yet, and not for somebody whose own check was withdrawn.
    /// </summary>
    [Theory]
    [InlineData("HousingListing", "TitleDeed", false)]
    [InlineData("HousingListing", "TitleDeed", true)]
    [InlineData("MarketplaceListing", "ProofOfOwnership", false)]
    [InlineData("MarketplaceListing", "ProofOfOwnership", true)]
    public async Task A_check_on_a_page_changes_nothing_about_its_owner(string kind, string paper, bool restricted)
    {
        var owner = await NewcomerAsync();

        if (restricted)
        {
            await LoseTheirPassportCheckAsync(owner);
        }

        var before = await HeldAsync(owner);
        before.SuggestedCountry.Should().Be("CA", "that is where they signed up");

        var check = await AskAboutAPageAsync(owner, kind, paper, countryCode: "MU");
        await DecideAsync(check, Approve);

        (await HeldAsync(owner)).Should().BeEquivalentTo(before);

        await DecideAsync(check, Withdraw);

        (await HeldAsync(owner)).Should().BeEquivalentTo(before);
    }

    // ── One of two checks on themselves ───────────────────────────────────

    [Fact]
    public async Task Withdrawing_one_of_two_checks_on_the_person_leaves_them_verified()
    {
        var person = await NewcomerAsync();
        var passport = await AskAboutThemselvesAsync(person);
        await DecideAsync(passport, Approve);
        await DecideAsync(await AskAboutACountryAsync(person, "MU"), Approve);

        await DecideAsync(passport, Withdraw);

        (await StandingAsync(person)).Should().Be(Verified);
    }

    /// <summary>
    /// Two checks of one kind. The profile records what somebody holds by kind, so this lost them Trust's own
    /// tier as well, and Community reads that one.
    /// </summary>
    [Fact]
    public async Task Withdrawing_one_of_two_countries_leaves_the_person_verified()
    {
        var person = await NewcomerAsync();
        var mauritius = await AskAboutACountryAsync(person, "MU");
        await DecideAsync(mauritius, Approve);
        await DecideAsync(await AskAboutACountryAsync(person, "CA"), Approve);

        await DecideAsync(mauritius, Withdraw);

        (await StandingAsync(person)).Should().Be(Verified);
        (await VerifiedCountriesAsync(person)).Should().Equal(
            ["CA"], "the country that was withdrawn is still gone");
    }

    /// <summary>
    /// Somebody who renews a permit is checked on one country twice, and lives there on either check (24 Dec 2026).
    /// Trust took the country away with whichever one was withdrawn, and so did Location.
    /// </summary>
    [Theory]
    [InlineData("the first")]
    [InlineData("the second")]
    public async Task Withdrawing_one_of_two_checks_on_a_country_leaves_the_country(string withdrawn)
    {
        var person = await NewcomerAsync();
        var first = await AskAboutACountryAsync(person, "MU");
        await DecideAsync(first, Approve);
        var second = await AskAboutACountryAsync(person, "MU");
        await DecideAsync(second, Approve);

        var before = await HeldAsync(person);
        before.Countries.Should().Equal(["MU"], "the starting point");
        before.Residencies.Should().Equal(["MU"], "the starting point");

        var (lost, kept) = withdrawn == "the first" ? (first, second) : (second, first);
        await DecideAsync(lost, Withdraw);

        (await HeldAsync(person)).Should().BeEquivalentTo(
            before, options => options.Excluding(held => held.Awards), "the points go with the check that earned them");
        (await ResidencyAsync(person)).Should().Be(
            (kept, (await CheckAsync(kept)).ExpiresAt), "it runs out with the check it still rests on");

        await DecideAsync(kept, Withdraw);

        var after = await HeldAsync(person);
        after.Countries.Should().BeEmpty("nothing stands for it any more");
        after.Residencies.Should().BeEmpty();
        after.Badges.Should().NotContain(BadgeType.CountryVerified);
    }

    /// <summary>
    /// A second check on a country they have proven takes nothing from them, whatever becomes of it (24 Dec 2026).
    /// Trust counted the country all along, and Location took the answer to the second check for the answer to both.
    /// </summary>
    [Theory]
    [InlineData(StillOpen, false)]
    [InlineData(StillOpen, true)]
    [InlineData(Refused, false)]
    [InlineData(Refused, true)]
    [InlineData(PartlyApproved, false)]
    [InlineData(PartlyApproved, true)]
    public async Task A_second_check_on_a_country_takes_nothing_from_the_first(string second, bool heardLast)
    {
        var person = await NewcomerAsync();
        var first = await AskAboutACountryAsync(person, "MU");

        if (heardLast)
        {
            await DecideAsync(first, Approve, meanwhile: AskAgainAsync);
        }
        else
        {
            await DecideAsync(first, Approve);
            await AskAgainAsync();
        }

        await ShouldLiveThereAsync(person, first);

        await DecideAsync(first, Withdraw);

        await ShouldLiveNowhereAsync(person);

        async Task AskAgainAsync()
        {
            var asked = await AskAboutACountryAsync(person, "MU");
            await Factory.DrainOutboxAsync();

            if (second != StillOpen)
            {
                await DecideAsync(asked, second == Refused ? Refuse : ApproveInPart);
            }
        }
    }

    /// <summary>Trust and Location say the same, in whatever order Location hears of the checks (24 Dec 2026).</summary>
    [Fact]
    public async Task The_order_of_the_news_changes_nothing_about_a_country()
    {
        var person = await NewcomerAsync();
        var first = await AskAboutACountryAsync(person, "MU");
        await DecideAsync(first, Approve);

        var second = await AskAboutACountryAsync(person, "MU");
        await DecideAsync(second, Approve, meanwhile: () => DecideAsync(first, Withdraw));
        await ShouldLiveThereAsync(person, second);

        var third = await AskAboutACountryAsync(person, "MU");
        await DecideAsync(third, Approve);
        await DecideAsync(second, Withdraw, meanwhile: () => DecideAsync(third, Withdraw));
        await ShouldLiveNowhereAsync(person);
    }

    /// <summary>
    /// A check that an appeal gives back ends when it always would have, and the one that was approved meanwhile lasts
    /// longer (24 Dec 2026).
    /// </summary>
    [Fact]
    public async Task A_country_lasts_as_long_as_the_longest_check_on_it()
    {
        var person = await NewcomerAsync();
        var older = await AskAboutACountryAsync(person, "MU");
        await DecideAsync(older, Approve);
        await DecideAsync(older, Withdraw);
        var newer = await AskAboutACountryAsync(person, "MU");
        await DecideAsync(newer, Approve);

        await DecideAppealAsync(person, older, "Approve");
        await ShouldLiveThereAsync(person, newer);

        await DecideAsync(newer, Withdraw);
        await ShouldLiveThereAsync(person, older);
    }

    [Fact]
    public async Task A_check_that_runs_out_leaves_a_country_that_another_one_proves()
    {
        var person = await NewcomerAsync();
        var first = await AskAboutACountryAsync(person, "MU");
        await DecideAsync(first, Approve);
        var second = await AskAboutACountryAsync(person, "MU");
        await DecideAsync(second, Approve);

        await LapseAsync(second);

        await ShouldLiveThereAsync(person, first);
    }

    /// <summary>Trust and Location both say Mauritius, for as long as this check lasts.</summary>
    private async Task ShouldLiveThereAsync(Person person, Guid check)
    {
        var held = await HeldAsync(person);

        held.Countries.Should().Equal(["MU"], "Trust counts it");
        held.Residencies.Should().Equal(["MU"], "Location says what Trust says");
        (await ResidencyAsync(person)).Should().Be((check, (await CheckAsync(check)).ExpiresAt));
    }

    private async Task ShouldLiveNowhereAsync(Person person)
    {
        var held = await HeldAsync(person);

        held.Countries.Should().BeEmpty("nothing stands for it any more");
        held.Residencies.Should().BeEmpty();
    }

    // ── The last one ───────────────────────────────────

    /// <summary>A check on their business stands throughout, and says nothing about who they are.</summary>
    [Fact]
    public async Task Withdrawing_the_only_check_on_the_person_still_drops_them()
    {
        var person = await NewcomerAsync();
        var passport = await AskAboutThemselvesAsync(person);
        await DecideAsync(passport, Approve);
        await DecideAsync(await AskAboutSomethingTheyRunAsync(person, "Business"), Approve);

        await DecideAsync(passport, Withdraw);

        (await StandingAsync(person)).Should().Be(Dropped);
    }

    /// <summary>The way back, for somebody dropped rightly and for anybody dropped before this was fixed.</summary>
    [Fact]
    public async Task Passing_a_new_check_gives_the_person_back_what_they_lost()
    {
        var person = await NewcomerAsync();
        var passport = await AskAboutThemselvesAsync(person);
        await DecideAsync(passport, Approve);
        await DecideAsync(passport, Withdraw);
        (await StandingAsync(person)).Should().Be(Dropped, "the starting point");

        await DecideAsync(await AskAboutThemselvesAsync(person), Approve);

        (await StandingAsync(person)).Should().Be(Verified);
    }

    // ── A refusal ───────────────────────────────────

    [Fact]
    public async Task Refusing_a_second_check_leaves_the_person_verified()
    {
        var person = await NewcomerAsync();
        await DecideAsync(await AskAboutThemselvesAsync(person), Approve);

        await DecideAsync(await AskAboutACountryAsync(person, "MU"), Refuse);

        (await StandingAsync(person)).Should().Be(Verified);
    }

    /// <summary>
    /// The refusal cannot simply be kept from the account because another check stands: they are waiting for it.
    /// </summary>
    [Fact]
    public async Task Somebody_waiting_hears_a_refusal_although_another_check_stands()
    {
        var person = await NewcomerAsync();
        await DecideAsync(await AskAboutThemselvesAsync(person), Approve);
        await DropAsync(person);

        var asked = await AskAboutACountryAsync(person, "MU");
        (await AccessAsync(person)).Should().Be("VerificationPending", "the starting point");

        await DecideAsync(asked, Refuse);

        (await AccessAsync(person)).Should().Be("LimitedAccess");
    }

    [Theory]
    [InlineData("the refusal")]
    [InlineData("the approval")]
    public async Task One_approval_verifies_somebody_with_two_checks_in_review(string first)
    {
        var person = await NewcomerAsync();
        var passport = await AskAboutThemselvesAsync(person);
        var country = await AskAboutACountryAsync(person, "MU");

        if (first == "the refusal")
        {
            await DecideAsync(country, Refuse);
            await DecideAsync(passport, Approve);
        }
        else
        {
            await DecideAsync(passport, Approve);
            await DecideAsync(country, Refuse);
        }

        (await StandingAsync(person)).Should().Be(Verified);
    }

    // ── Part of a check ───────────────────────────────────

    /// <summary>
    /// The points are counted after both answers, because they are given for the check and not for each answer
    /// about it. A check on something they run says nothing about who they are, whole or in part.
    /// </summary>
    [Theory]
    [InlineData("Identity", BadgeType.GovernmentIdVerified, 1)]
    [InlineData("Country", BadgeType.CountryVerified, 1)]
    [InlineData("Business", BadgeType.VerifiedBusiness, 1)]
    [InlineData("Organization", BadgeType.VerifiedOrganization, 0)]
    public async Task Part_of_a_check_gives_nothing_until_the_rest_is_approved(string kind, BadgeType badge, int awards)
    {
        var person = await NewcomerAsync();
        var before = await HeldAsync(person);

        var check = await AskAboutAsync(person, kind);
        await DecideAsync(check, ApproveInPart);

        (await HeldAsync(person)).Should().BeEquivalentTo(before);

        await DecideAsync(check, Approve);

        string[] countries = kind == "Country" ? ["MU"] : [];
        var after = await HeldAsync(person);
        after.Standing.Should().Be(kind is "Identity" or "Country" ? Verified : before.Standing);
        after.Badges.Except(before.Badges).Should().Contain(badge);
        after.Countries.Should().Equal(countries);
        after.Residencies.Should().Equal(countries);
        after.Awards.Should().HaveCount(before.Awards.Count + awards);
    }

    [Fact]
    public async Task Part_of_a_second_check_leaves_a_verified_person_as_they_were()
    {
        var person = await NewcomerAsync();
        await DecideAsync(await AskAboutThemselvesAsync(person), Approve);
        var before = await HeldAsync(person);
        before.Standing.Should().Be(Verified, "the starting point");

        await DecideAsync(await AskAboutACountryAsync(person, "MU"), ApproveInPart);

        (await HeldAsync(person)).Should().BeEquivalentTo(before);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Withdrawing_a_partly_approved_check_takes_nothing(bool verifiedAlready)
    {
        var person = await NewcomerAsync();

        if (verifiedAlready)
        {
            await DecideAsync(await AskAboutThemselvesAsync(person), Approve);
        }

        var before = await HeldAsync(person);

        var check = await AskAboutACountryAsync(person, "MU");
        await DecideAsync(check, ApproveInPart);
        await DecideAsync(check, Withdraw);

        (await HeldAsync(person)).Should().BeEquivalentTo(before);
    }

    /// <summary>
    /// They sent everything again as a new check, and that one was approved. The first never gave them the
    /// country, so withdrawing it cannot take the country away.
    /// </summary>
    [Fact]
    public async Task Withdrawing_a_partly_approved_check_leaves_what_a_later_one_gave()
    {
        var person = await NewcomerAsync();
        var partly = await AskAboutACountryAsync(person, "MU");
        await DecideAsync(partly, ApproveInPart);
        await DecideAsync(await AskAboutACountryAsync(person, "MU"), Approve);
        var before = await HeldAsync(person);
        before.Residencies.Should().Equal(["MU"], "the starting point");

        await DecideAsync(partly, Withdraw);

        (await HeldAsync(person)).Should().BeEquivalentTo(before);
    }

    [Fact]
    public async Task Dismissing_an_appeal_leaves_the_check_partly_approved()
    {
        var person = await NewcomerAsync();
        var check = await AskAboutThemselvesAsync(person);
        await DecideAsync(check, ApproveInPart);
        var before = await HeldAsync(person);

        await DecideAppealAsync(person, check, "Reject");

        (await HeldAsync(person)).Should().BeEquivalentTo(before);

        var told = (await ReadCheckAsync(person, check)).Verification;
        told.Status.Should().Be("PartiallyApproved");
        told.RejectionReasonDetails.Should().Be(StillNeeded, "it is still what they have to send");
    }

    [Fact]
    public async Task Upholding_an_appeal_gives_the_whole_of_a_partly_approved_check()
    {
        var person = await NewcomerAsync();
        var check = await AskAboutThemselvesAsync(person);
        await DecideAsync(check, ApproveInPart);
        var before = await HeldAsync(person);

        await DecideAppealAsync(person, check, "Approve");

        var after = await HeldAsync(person);
        after.Standing.Should().Be(Verified);
        after.Awards.Should().HaveCount(before.Awards.Count + 1);
    }

    [Theory]
    [InlineData(
        "en",
        "Part of your verification was approved",
        "We could confirm part of your identity verification, but not all of it, so nothing changes yet. "
            + StillNeeded + " You can send what is missing and ask again.",
        "You are verified on Diaspora")]
    [InlineData(
        "fr",
        "Une partie de votre vérification a été approuvée",
        "Nous avons pu confirmer une partie de votre vérification, mais pas la totalité : rien ne change pour "
            + "l'instant. " + StillNeeded + " Vous pouvez envoyer ce qui manque et refaire votre demande.",
        "Votre compte Diaspora est vérifié")]
    public async Task The_person_is_told_what_is_still_missing(string language, string title, string body, string whole)
    {
        var person = await NewcomerAsync();
        await SucceededAsync(await person.Client.PutAsJsonAsync(
            "/api/v1/notifications/preferences", new { language }, JsonOptions));

        var check = await AskAboutThemselvesAsync(person);
        await DecideAsync(check, ApproveInPart);

        (await NoticesAsync(person, check)).Should().Equal(new Notice(title, body));

        var told = (await ReadCheckAsync(person, check)).Verification;
        told.Status.Should().Be("PartiallyApproved");
        told.RejectionReasonDetails.Should().Be(StillNeeded, "the form says it again when they come back");

        await DecideAsync(check, Approve);

        (await NoticesAsync(person, check)).Select(notice => notice.Title).Should().BeEquivalentTo(title, whole);
        (await ReadCheckAsync(person, check)).Verification.RejectionReasonDetails.Should().BeNull();
    }

    [Fact]
    public async Task A_reviewer_who_approves_part_of_a_check_has_to_say_what_is_missing()
    {
        var check = await AskAboutThemselvesAsync(await NewcomerAsync());

        var answer = await (await StaffAsync()).Client.PostAsJsonAsync(
            $"{Verifications}/{check}/review",
            new { decision = "PartiallyApprove", notes = "The name checks out." },
            JsonOptions);

        answer.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    // ── What only Identity can vouch for ───────────────────────────────────

    /// <summary>
    /// A phone number and an email address are verified by confirming them, and Identity is who sees that happen.
    /// There is nothing for the member to ask for, so nothing is opened and nothing is given.
    /// </summary>
    [Theory]
    [InlineData("Phone", false)]
    [InlineData("Phone", true)]
    [InlineData("Email", false)]
    [InlineData("Email", true)]
    public async Task A_member_cannot_ask_for_what_Identity_confirms(string kind, bool restricted)
    {
        var person = await NewcomerAsync();

        if (restricted)
        {
            await LoseTheirPassportCheckAsync(person);
        }

        var before = await HeldAsync(person);
        var asked = await ChecksAsync(person);

        var refusal = await person.Client.PostAsJsonAsync(Verifications, new { type = kind }, JsonOptions);

        refusal.StatusCode.Should().Be(HttpStatusCode.BadRequest, "the app shows a 400's reason and replaces a 403's");

        using (var problem = JsonDocument.Parse(await refusal.Content.ReadAsStringAsync()))
        {
            problem.RootElement.GetProperty("code").GetString().Should().Be("trust.verification.not-requestable");
            problem.RootElement.GetProperty("detail").GetString().Should().Be(
                "You do not need to ask for this. We verify a phone number or an email address when you confirm it.");
        }

        (await HeldAsync(person)).Should().BeEquivalentTo(before);
        (await ChecksAsync(person)).Should().Equal(asked);
    }

    // ── What only a page can ask for ───────────────────────────────────

    /// <summary>
    /// A home and an item for sale have a kind of check of their own (24 Dec 2026). Trust's form does not say which
    /// one it is about, so nobody could be shown the answer, and it is asked for on the page instead.
    /// </summary>
    [Theory]
    [InlineData("HousingListing", "TitleDeed")]
    [InlineData("MarketplaceListing", "ProofOfOwnership")]
    public async Task A_check_on_a_page_is_asked_for_on_that_page(string kind, string paper)
    {
        var person = await NewcomerAsync();
        var asked = await ChecksAsync(person);

        var refusal = await person.Client.PostAsJsonAsync(Verifications, new
        {
            type = kind,
            documents = new[]
            {
                new { documentType = paper, documentReference = await person.Client.UploadDocumentAsync() }
            }
        }, JsonOptions);

        refusal.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        using (var problem = JsonDocument.Parse(await refusal.Content.ReadAsStringAsync()))
        {
            problem.RootElement.GetProperty("code").GetString().Should().Be("trust.verification.not-requestable");
            problem.RootElement.GetProperty("detail").GetString().Should().Be(
                "Ask for this check on the page it is about.");
        }

        (await ChecksAsync(person)).Should().Equal(asked, "nothing is opened");
    }

    // ── A restriction on their money ───────────────────────────────────

    /// <summary>How a new member comes to use money, before anybody has checked who they are.</summary>
    [Fact]
    public async Task A_confirmed_phone_number_opens_a_new_members_account() =>
        (await HeldAsync(await NewcomerAsync())).Standing.Money.Should().Be(FinancialAccountStatus.Active);

    /// <summary>The address is theirs, so they get what it earns. It does not say who they are.</summary>
    [Fact]
    public async Task Confirming_an_email_address_leaves_a_restriction_in_place()
    {
        var (_, auth) = await RegisterAndVerifyAsync();
        var person = SignedInAs(auth.User.Id, auth.Tokens.AccessToken);
        await LoseTheirPassportCheckAsync(person);
        var before = await HeldAsync(person);

        await ConfirmEmailAsync(auth.User.Id, auth.User.Email!);

        var after = await HeldAsync(person);
        after.Badges.Except(before.Badges).Should().Equal(BadgeType.EmailVerified);
        after.Awards.Except(before.Awards).Should().Equal(ReputationActions.EmailVerified);
        after.Standing.Money.Should().Be(FinancialAccountStatus.Restricted);
    }

    [Theory]
    [InlineData("Business")]
    [InlineData("Organization")]
    public async Task A_check_on_something_they_run_leaves_a_restriction_in_place(string kind)
    {
        var person = await NewcomerAsync();
        await LoseTheirPassportCheckAsync(person);

        await DecideAsync(await AskAboutSomethingTheyRunAsync(person, kind), Approve);

        var standing = await StandingAsync(person);
        standing.Money.Should().Be(FinancialAccountStatus.Restricted);
        standing.Recommended.Should().Be("unverified", "nobody has checked who they are since");
    }

    /// <summary>
    /// The news of two checks travels apart, and a delivery that fails is tried again later. Their money goes by what
    /// stands when it hears, and not by what stood when the message was written (2 Jan 2027).
    /// </summary>
    [Fact]
    public async Task A_withdrawal_heard_after_a_new_approval_leaves_their_money_open()
    {
        var person = await NewcomerAsync();
        var first = await AskAboutThemselvesAsync(person);
        await DecideAsync(first, Approve);

        await DecideAsync(first, Withdraw, meanwhile: async () =>
            await DecideAsync(await AskAboutThemselvesAsync(person), Approve));

        (await StandingAsync(person)).Should().Be(Verified, "the second check stands");
    }

    /// <summary>The same the other way round: an approval that is heard late gives back nothing that is gone by then.</summary>
    [Fact]
    public async Task An_approval_heard_after_the_last_check_went_lifts_nothing()
    {
        var person = await NewcomerAsync();
        var passport = await AskAboutThemselvesAsync(person);
        var country = await AskAboutACountryAsync(person, "GB");
        await DecideAsync(passport, Approve);

        await DecideAsync(country, Approve, meanwhile: async () =>
        {
            await DecideAsync(country, Withdraw);
            await DecideAsync(passport, Withdraw);
        });

        (await StandingAsync(person)).Should().Be(Dropped, "no check stands");
    }

    // ── Bringing somebody back ───────────────────────────────────

    [Fact]
    public async Task Upholding_an_appeal_gives_back_what_the_withdrawal_took()
    {
        var person = await NewcomerAsync();
        var passport = await AskAboutThemselvesAsync(person);
        await DecideAsync(passport, Approve);
        await DecideAsync(passport, Withdraw);
        (await StandingAsync(person)).Should().Be(Dropped, "the starting point");

        await DecideAppealAsync(person, passport, "Approve");

        (await StandingAsync(person)).Should().Be(Verified);
    }

    [Fact]
    public async Task Staff_bring_somebody_back_with_an_approval_that_still_stands()
    {
        var person = await NewcomerAsync();
        var passport = await AskAboutThemselvesAsync(person);
        await DecideAsync(passport, Approve);
        await DropAsync(person);

        (await ReapplyAsync(passport)).Should().Be(HttpStatusCode.OK);

        (await StandingAsync(person)).Should().Be(Verified);
    }

    [Fact]
    public async Task An_approval_that_has_run_out_brings_nobody_back()
    {
        var person = await NewcomerAsync();
        var passport = await AskAboutThemselvesAsync(person);
        await DecideAsync(passport, Approve);
        await DropAsync(person);
        await RunOutAsync(passport);

        (await ReapplyAsync(passport)).Should().Be(HttpStatusCode.Conflict);

        (await AccessAsync(person)).Should().Be("LimitedAccess");
    }

    /// <summary>Leaves somebody at limited access with their money restricted, the way staff do it.</summary>
    private async Task LoseTheirPassportCheckAsync(Person person)
    {
        var passport = await AskAboutThemselvesAsync(person);
        await DecideAsync(passport, Approve);
        await DecideAsync(passport, Withdraw);

        (await StandingAsync(person)).Should().Be(Dropped, "the starting point");
    }

    private async Task<HttpStatusCode> ReapplyAsync(Guid verificationId)
    {
        var response = await (await StaffAsync()).Client.PostAsync(
            $"{Verifications}/{verificationId}/reapply-outcome", content: null);

        await Factory.DrainOutboxAsync();

        return response.StatusCode;
    }

    /// <summary>Leaves the account at limited access although a check still stands, which no decision does now.</summary>
    private async Task DropAsync(Person person)
    {
        var id = UserId.From(person.Id);

        using var scope = Factory.Services.CreateScope();

        var dropped = await scope.ServiceProvider.GetRequiredService<DiasporaDbContext>()
            .Set<User>()
            .Where(user => user.Id == id)
            .ExecuteUpdateAsync(setters => setters.SetProperty(user => user.AccessState, AccessState.LimitedAccess));

        dropped.Should().Be(1);
    }

    /// <summary>Puts the end of an approval behind us, without anybody having acted on it yet.</summary>
    private async Task RunOutAsync(Guid verificationId)
    {
        var id = VerificationRequestId.From(verificationId);

        using var scope = Factory.Services.CreateScope();

        var ended = await scope.ServiceProvider.GetRequiredService<DiasporaDbContext>()
            .Set<VerificationRequest>()
            .Where(request => request.Id == id)
            .ExecuteUpdateAsync(setters => setters.SetProperty(
                request => request.ExpiresAt, (DateTimeOffset?)DateTimeOffset.UtcNow.AddDays(-1)));

        ended.Should().Be(1);
    }

    // ── What the platform says about a person ───────────────────────────────────

    /// <summary>Identity's access state, Trust's tier, their money, and what they may be recommended.</summary>
    private sealed record Standing(string Access, TrustTier Tier, FinancialAccountStatus Money, string? Recommended);

    private async Task<Standing> StandingAsync(Person person)
    {
        using var scope = Factory.Services.CreateScope();
        var services = scope.ServiceProvider;

        var profile = await services.GetRequiredService<ITrustProfileRepository>()
            .GetByUserReadOnlyAsync(UserId.From(person.Id));

        var account = await services.GetRequiredService<IFinancialAccountRepository>()
            .FindByOwnerAsync(person.Id, FinancialAccountType.Personal);

        var signals = await services.GetRequiredService<ISignalStore>()
            .ReadRecentAsync(UserId.From(person.Id), 100);

        return new Standing(
            await AccessAsync(person),
            profile!.Tier,
            account!.Status,
            signals.FirstOrDefault(signal => signal.Kind == SignalKind.Verification)?.Key);
    }

    private async Task<IReadOnlyList<string>> VerifiedCountriesAsync(Person person)
    {
        using var scope = Factory.Services.CreateScope();

        var profile = await scope.ServiceProvider.GetRequiredService<ITrustProfileRepository>()
            .GetByUserReadOnlyAsync(UserId.From(person.Id));

        return [.. profile!.Countries.Where(country => country.IsVerified).Select(country => country.CountryCode)];
    }

    /// <summary>
    /// Everything a check can give somebody: their standing, their badges, the countries Trust and Location
    /// each say they live in, the one their suggestions come from, and points.
    /// </summary>
    private sealed record Held(
        Standing Standing,
        IReadOnlyList<BadgeType> Badges,
        IReadOnlyList<string> Countries,
        IReadOnlyList<string> Residencies,
        string? SuggestedCountry,
        IReadOnlyList<string> Awards);

    private async Task<Held> HeldAsync(Person person)
    {
        // Confirming a phone number is a check of its own, and a newcomer's has not been delivered yet.
        await Factory.DrainOutboxAsync();

        using var scope = Factory.Services.CreateScope();
        var services = scope.ServiceProvider;
        var member = UserId.From(person.Id);

        var profile = await services.GetRequiredService<ITrustProfileRepository>().GetByUserReadOnlyAsync(member);

        var residencies = await services.GetRequiredService<IVerifiedResidencyRepository>().ListByUserAsync(member);

        var signals = await services.GetRequiredService<ISignalStore>().ReadRecentAsync(member, 100);

        var points = await services.GetRequiredService<IReputationProfileRepository>()
            .ListEventsAsync(member, new PaginationRequest { PageSize = 50 });

        return new Held(
            await StandingAsync(person),
            [.. profile!.Badges.Where(badge => badge.IsActive).Select(badge => badge.Badge)],
            await VerifiedCountriesAsync(person),
            [
                .. residencies.Where(residency => residency.IsVerifiedAt(DateTimeOffset.UtcNow))
                    .Select(residency => residency.CountryCode.Value)
            ],
            signals.FirstOrDefault(signal => signal.Kind == SignalKind.Location)?.Context.CountryCode,
            [.. points.Items.Where(entry => entry.SourceType == "verification").Select(entry => entry.ActionType)]);
    }

    /// <summary>The check that the only country they live in rests on, and when it runs out.</summary>
    private async Task<(Guid? Check, DateTimeOffset? Until)> ResidencyAsync(Person person)
    {
        using var scope = Factory.Services.CreateScope();

        var residency = (await scope.ServiceProvider.GetRequiredService<IVerifiedResidencyRepository>()
            .ListByUserAsync(UserId.From(person.Id))).Single();

        return (residency.VerificationId, residency.ExpiresAt);
    }

    /// <summary>Every check on the person, as their own list names them.</summary>
    private static async Task<IReadOnlyList<Guid>> ChecksAsync(Person person)
    {
        var answer = await person.Client.GetAsync($"{Verifications}?pageSize=50");
        await SucceededAsync(answer);

        using var list = JsonDocument.Parse(await answer.Content.ReadAsStringAsync());

        return
        [
            .. list.RootElement.GetProperty("data").GetProperty("items").EnumerateArray()
                .Select(item => item.GetProperty("verificationId").GetGuid())
        ];
    }

    // ── Asking ───────────────────────────────────

    private static Task<Guid> AskAboutAsync(Person person, string kind) => kind switch
    {
        "Identity" => AskAboutThemselvesAsync(person),
        "Country" => AskAboutACountryAsync(person, "MU"),
        _ => AskAboutSomethingTheyRunAsync(person, kind)
    };

    /// <summary>A check on a home or an item of theirs, asked for the way the module that shows it does.</summary>
    private async Task<Guid> AskAboutAPageAsync(Person owner, string kind, string paper, string countryCode)
    {
        using var scope = Factory.Services.CreateScope();

        var asked = await scope.ServiceProvider.GetRequiredService<ITrustVerificationSubmission>().SubmitAsync(
            new TrustVerificationSubmissionRequest
            {
                VerificationType = kind,
                SubmittedBy = owner.Id,
                Subject = TrustVerificationSubject.For(kind, Guid.NewGuid()),
                Evidence = [TrustVerificationEvidence.Document(await owner.Client.UploadIdentityPhotoAsync(), paper)],
                CountryCode = countryCode
            });

        return asked.Value.VerificationId;
    }
}
