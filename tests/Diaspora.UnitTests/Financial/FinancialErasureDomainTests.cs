using Diaspora.Modules.Financial.Domain.Accounts;
using Diaspora.Modules.Financial.Domain.Advertising;
using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Financial.Domain.Giving;
using Diaspora.Modules.Financial.Domain.Identifiers;
using Diaspora.Modules.Financial.Domain.Policies;
using Diaspora.Modules.Financial.Domain.ValueObjects;
using Diaspora.Modules.Financial.Domain.Withdrawals;
using Diaspora.UnitTests.Financial.TestData;
using FluentAssertions;
using Xunit;

namespace Diaspora.UnitTests.Financial;

/// <summary>
/// What an erasure asks of the financial aggregates — 22 Dec 2026, PR 6. Each keeps the figures and lets go of the
/// person, once, and says beforehand whether there is anything to let go of.
/// </summary>
public sealed class FinancialErasureDomainTests
{
    private const string Erased = "Deleted member";

    private static readonly DateTimeOffset Now = FinancialTestData.Now;
    private static readonly Guid Member = Guid.NewGuid();

    // ── The account ──────────────────────────────────────────────────────────────────────────

    [Fact]
    public void A_closed_account_forgets_its_holder_and_why_it_was_once_restricted()
    {
        var account = FinancialAccount.Open(
            FinancialAccountId.New(), Member, FinancialAccountType.Personal, "GBP", "Ama Mensah", Now);
        account.Activate(Now);
        account.Restrict("Two cards in another name.", Now);
        account.Close(Now);

        account.NamesHolder(Erased).Should().BeTrue();

        account.ForgetHolder(Erased, Now);

        account.DisplayName.Should().Be(Erased);
        account.RestrictionReason.Should().BeNull();
        account.Status.Should().Be(FinancialAccountStatus.Closed);
        account.OwnerId.Should().Be(Member, "the books are keyed to an identifier, and it no longer names anybody");
        account.NamesHolder(Erased).Should().BeFalse("the next run has nothing left to do");
    }

    /// <summary>
    /// A closed account is how everything that opens one knows the member has gone, so nothing that arrives late may
    /// move it out of that.
    /// </summary>
    [Fact]
    public void A_closed_account_stays_closed_whatever_arrives_afterwards()
    {
        var account = FinancialTestData.Account();
        account.Close(Now);
        var revision = account.Revision;

        account.Close(Now.AddDays(1));
        account.Restrict("The check was withdrawn.", Now.AddDays(1));

        account.Status.Should().Be(FinancialAccountStatus.Closed);
        account.RestrictionReason.Should().BeNull();
        account.Revision.Should().Be(revision, "neither changed anything");
    }

    // ── What they gave ───────────────────────────────────────────────────────────────────────

    [Fact]
    public void A_gift_keeps_its_figures_and_loses_what_was_written_on_it()
    {
        var donation = Donation.Pledge(
            DonationId.New(), Member, isAnonymous: false, BeneficiaryType.Community, FinancialTestData.Gbp_(20m),
            "DON-1", Now, message: "For my aunt Efua, who taught me to read.");
        var contribution = CommunityContribution.Monetary(
            CommunityContributionId.New(), ContributionFundId.New(), "roof", Member, isAnonymous: false,
            FinancialTestData.Gbp_(5m), "CON-1", Now, message: "From Ama and the children.");

        donation.ForgetMessage(Now);
        contribution.ForgetMessage(Now);

        donation.Message.Should().BeNull();
        donation.AmountMinorUnits.Should().Be(2_000);
        donation.ReceiptReference.Should().Be("DON-1");
        contribution.Message.Should().BeNull();
        contribution.AmountMinorUnits.Should().Be(500);
    }

    // ── What they raised ─────────────────────────────────────────────────────────────────────

    [Fact]
    public void A_fundraiser_somebody_ran_for_themselves_names_nobody_afterwards_and_keeps_its_story()
    {
        var fundraiser = Fundraiser(BeneficiaryType.Member, Member, "Ama Mensah");

        fundraiser.NamesOrganizer(Erased).Should().BeTrue();
        fundraiser.ForgetOrganizer(Erased, Now);

        fundraiser.OrganizerName.Should().Be(Erased);
        fundraiser.BeneficiaryName.Should().Be(Erased, "it was raised for the person who has gone");
        fundraiser.Story.Should().Be("The roof came off in the storm.");
        fundraiser.Title.Should().Be("A roof for the winter");
        fundraiser.CoverImageReference.Should().BeNull("the file goes with the account that uploaded it");
        fundraiser.GalleryReferences.Should().BeEmpty();
        fundraiser.NamesOrganizer(Erased).Should().BeFalse();
    }

    [Theory]
    [InlineData(BeneficiaryType.Organization)]
    [InlineData(BeneficiaryType.Member)]
    public void A_fundraiser_for_somebody_else_still_says_who_it_was_for(BeneficiaryType kind)
    {
        var fundraiser = Fundraiser(kind, Guid.NewGuid(), "Kite Street School");

        fundraiser.ForgetOrganizer(Erased, Now);

        fundraiser.OrganizerName.Should().Be(Erased);
        fundraiser.BeneficiaryName.Should().Be("Kite Street School", "people gave because of who it was for");
        fundraiser.NamesOrganizer(Erased).Should().BeFalse();
    }

    [Fact]
    public void A_cause_loses_the_organisers_name_and_numbers_and_keeps_what_it_raised()
    {
        var cause = DonationCause.Open(
            DonationCauseId.New(), "roof", "A roof for the winter", "The roof came off.", BeneficiaryType.Member,
            "Ama Mensah", "GBP", Now);
        cause.SetContact("+447700900123", "+447700900124", "GB", Now);
        cause.SetPresentation(null, null, ContributionUrgency.High, "Leeds", "media:roof", Now);
        cause.RecordDonation(FinancialTestData.Gbp_(40m), Now);

        cause.NamesOrganizer(Erased).Should().BeTrue();
        cause.ForgetOrganizer(Erased, Now);

        cause.OrganizerName.Should().Be(Erased);
        cause.ContactPhone.Should().BeNull();
        cause.ContactWhatsapp.Should().BeNull();
        cause.MediaReference.Should().BeNull();
        cause.RaisedMinorUnits.Should().Be(4_000);
        cause.SupporterCount.Should().Be(1);
        cause.NamesOrganizer(Erased).Should().BeFalse();
    }

    /// <summary>A number alone is enough to be reached on, whatever the name already says.</summary>
    [Fact]
    public void A_cause_that_only_keeps_a_number_still_has_something_to_forget()
    {
        var cause = DonationCause.Open(
            DonationCauseId.New(), "roof", "A roof", "The roof came off.", BeneficiaryType.Member, Erased, "GBP", Now);
        cause.SetContact(null, "+447700900124", "GB", Now);

        cause.NamesOrganizer(Erased).Should().BeTrue();
        cause.ForgetOrganizer(Erased, Now);
        cause.NamesOrganizer(Erased).Should().BeFalse();
    }

    [Fact]
    public void An_update_keeps_what_it_told_people_and_loses_its_author_and_their_pictures()
    {
        var update = Update(Fundraiser(BeneficiaryType.Member, Member, "Ama Mensah"), "media:beams", "media:tiles");

        update.NamesAuthor(Erased).Should().BeTrue();
        update.ForgetAuthor(Erased, Now);

        update.AuthorName.Should().Be(Erased);
        update.Media.Should().BeEmpty();
        update.Title.Should().Be("The beams are up");
        update.Body.Should().Be("Two more weeks.");
        update.NamesAuthor(Erased).Should().BeFalse();
    }

    /// <summary>
    /// A row whose name is gone can still hold a picture, whose file is gone as well. Each says so, or the next run
    /// would pass it by.
    /// </summary>
    [Fact]
    public void A_picture_alone_is_still_something_to_forget()
    {
        var fundraiser = Fundraiser(BeneficiaryType.Member, Member, Erased, organiser: Erased);
        var update = Update(fundraiser, "media:beams");
        var cause = DonationCause.Open(
            DonationCauseId.New(), "roof", "A roof", "The roof came off.", BeneficiaryType.Member, Erased, "GBP", Now);
        cause.SetPresentation(null, null, ContributionUrgency.High, null, "media:roof", Now);

        fundraiser.NamesOrganizer(Erased).Should().BeTrue();
        update.NamesAuthor(Erased).Should().BeTrue();
        cause.NamesOrganizer(Erased).Should().BeTrue();

        fundraiser.ForgetOrganizer(Erased, Now);
        update.ForgetAuthor(Erased, Now);
        cause.ForgetOrganizer(Erased, Now);

        fundraiser.NamesOrganizer(Erased).Should().BeFalse();
        update.NamesAuthor(Erased).Should().BeFalse();
        cause.NamesOrganizer(Erased).Should().BeFalse();
    }

    // ── What they advertised ─────────────────────────────────────────────────────────────────

    [Fact]
    public void An_ad_keeps_what_was_spent_and_loses_every_word_and_picture_the_advertiser_chose()
    {
        var ad = AdCampaign.Draft(
            AdCampaignId.New(), Member, "Ama's kitchen, spring", AdCampaignObjective.Traffic,
            Money.FromMinorUnits(10_000, "GBP"), DateWindow.Create(Now, Now.AddDays(30))).Value;
        ad.SetCreative(Guid.NewGuid(), "Jollof on Sundays", "Call Ama on 07700 900123.", "Order now");
        ad.Submit(Now);
        ad.MarkFunded(MonetizationPurchaseId.New());
        ad.Reject(Guid.NewGuid(), "A phone number may not be in the text.", Now);
        ad.Appeal("It is my own number.", Now);

        ad.HoldsAdvertisersWords.Should().BeTrue();
        ad.ForgetWords();

        ad.Name.Should().Be(AdCampaign.ForgottenName);
        ad.Headline.Should().BeNull();
        ad.Body.Should().BeNull();
        ad.CallToActionLabel.Should().BeNull();
        ad.AppealNote.Should().BeNull();
        ad.CreativeMediaId.Should().BeNull();
        ad.BudgetMinorUnits.Should().Be(10_000);
        ad.PurchaseId.Should().NotBeNull();
        ad.ReviewNote.Should().Be("A phone number may not be in the text.", "that is what a reviewer decided");
        ad.HoldsAdvertisersWords.Should().BeFalse();
    }

    // ── Where money was sent ─────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("Paypal ama.mensah@example.com", null, "Paypal account")]
    [InlineData("Paypal ama.mensah@example.com", "paypal", "Paypal account")]
    [InlineData("ama.mensah@example.com", null, "Payout account")]
    [InlineData("Barclays ••••4417", null, "Barclays ••••4417")]
    [InlineData("Barclays ••••4417", "flutterwave", "Barclays ••••4417")]
    [InlineData("stripe account", "stripe", "stripe account")]
    [InlineData("Ama Mensah savings ••••4417", "flutterwave", "Flutterwave ••••4417")]
    [InlineData("Ama Mensah savings", "flutterwave", "Flutterwave account")]
    [InlineData("Ama's phone, 07700 900123", null, "Payout account")]
    public void A_payout_label_keeps_which_account_and_never_whose(string label, string? provider, string expected)
    {
        DestinationLabels.WithoutThePerson(label, provider).Should().Be(expected);

        DestinationLabels.WithoutThePerson(expected, provider).Should().Be(expected, "a second run changes nothing");
    }

    [Theory]
    [InlineData("paypal", "ama.mensah@example.com", "Paypal ama.mensah@example.com")]
    [InlineData("flutterwave", "+2348012345678", "Flutterwave ••••5678")]
    [InlineData("stripe", "abc", "Stripe ••••abc")]
    public void A_member_still_reads_the_address_their_money_goes_to(
        string provider, string identity, string expected) =>
        DestinationLabels.For(provider, identity).Should().Be(expected);

    /// <summary>
    /// A provider that refuses a payout answers in its own words, and they can quote what it was sent. Everything
    /// else in the sentence is why the money did not go out.
    /// </summary>
    [Theory]
    [InlineData(
        "RECEIVER_UNREGISTERED: ama.mensah@example.com does not have an account.",
        "RECEIVER_UNREGISTERED: account does not have an account.")]
    [InlineData("Invalid account number 0690000031.", "Invalid account number account.")]
    [InlineData("044:0690000031 was not found", "044:account was not found")]
    [InlineData("No wallet for +2348012345678", "No wallet for account")]
    [InlineData("Receiver WDJJHEBZ4X2LY is locked", "Receiver account is locked")]
    [InlineData("not_allowed: acct_1Q2w3E4r5T6y cannot be paid.", "not_allowed: account cannot be paid.")]
    [InlineData("The settlement provider did not answer.", "The settlement provider did not answer.")]
    [InlineData("Transfer of 500000.00 is over the limit.", "Transfer of 500000.00 is over the limit.")]
    [InlineData("debug_id=90957fca61718", "debug_id=90957fca61718")]
    [InlineData(
        "No transfer for 0f8fad5b-d9cb-469f-a165-708677289501.",
        "No transfer for 0f8fad5b-d9cb-469f-a165-708677289501.")]
    public void What_a_provider_answered_keeps_the_reason_and_never_the_address(string words, string expected)
    {
        DestinationLabels.WithoutTheAddress(words).Should().Be(expected);

        DestinationLabels.WithoutTheAddress(expected).Should().Be(expected, "a second run changes nothing");
    }

    [Fact]
    public void A_refused_withdrawal_forgets_the_address_the_refusal_quotes()
    {
        var withdrawal = Payout("Paypal account");
        withdrawal.MarkFailed("receiver_unconfirmed", "ama.mensah@example.com has not been confirmed.", Now);

        withdrawal.NamesItsOwner.Should().BeTrue("the label says nothing, and the refusal does");
        withdrawal.ForgetDestination(Now);

        withdrawal.FailureMessage.Should().Be("account has not been confirmed.");
        withdrawal.FailureCode.Should().Be("receiver_unconfirmed");
        withdrawal.Status.Should().Be(WithdrawalStatus.Failed);
        withdrawal.NamesItsOwner.Should().BeFalse();
    }

    [Fact]
    public void A_refusal_as_long_as_its_column_is_no_longer_once_the_number_in_it_is_a_word()
    {
        var withdrawal = Payout("Paypal account");
        var refusal = "No account 123456. ".PadRight(FinancialLimits.MaxReasonLength, '.');
        withdrawal.MarkFailed("receiver_unknown", refusal, Now);

        withdrawal.ForgetDestination(Now);

        withdrawal.FailureMessage.Should().StartWith("No account account. ")
            .And.HaveLength(FinancialLimits.MaxReasonLength);
        withdrawal.NamesItsOwner.Should().BeFalse("a second run finds nothing left to do");
    }

    [Fact]
    public void A_withdrawal_forgets_the_address_it_was_paid_to_and_keeps_the_payment()
    {
        var withdrawal = Payout("Paypal ama.mensah@example.com");
        var events = withdrawal.DomainEvents.Count;

        withdrawal.NamesItsOwner.Should().BeTrue();
        withdrawal.ForgetDestination(Now);

        withdrawal.DestinationLabel.Should().Be("Paypal account");
        withdrawal.GrossMinorUnits.Should().Be(10_000);
        withdrawal.NamesItsOwner.Should().BeFalse();
        withdrawal.DomainEvents.Should().HaveCount(events, "nobody has to do anything about it");
    }

    private static Campaign Fundraiser(
        BeneficiaryType kind, Guid beneficiary, string name, string organiser = "Ama Mensah") =>
        Campaign.Open(
            CampaignId.New(), Member, organiser, "A roof for the winter", "We need a roof.",
            "The roof came off in the storm.", CampaignCategory.Emergency, kind, name, "GBP", 2,
            acceptedTerms: true, Now, beneficiaryId: beneficiary, coverImageReference: "media:roof",
            gallery: ["media:storm", "media:yard"]).Value;

    private static Withdrawal Payout(string label) =>
        Withdrawal.Request(
            WithdrawalId.New(), Member, FinancialAccountId.New(), WalletId.New(), PayoutDestinationId.New(), label,
            Money.FromMinorUnits(10_000, "GBP"), Money.FromMinorUnits(250, "GBP"), Now);

    /// <summary>What supporters of a fundraiser were told. Only a published one has any.</summary>
    private static CampaignUpdate Update(Campaign fundraiser, params string[] pictures)
    {
        var cause = DonationCause.Open(
            DonationCauseId.New(), "roof", fundraiser.Title, fundraiser.Summary, fundraiser.BeneficiaryType,
            fundraiser.OrganizerName, "GBP", Now);
        fundraiser.MoveTo(CampaignStatus.PendingReview, Now).IsSuccess.Should().BeTrue();
        fundraiser.Publish(cause, Now).IsSuccess.Should().BeTrue();

        return CampaignUpdate.Publish(
            CampaignUpdateId.New(), fundraiser, Member, "The beams are up", "Two more weeks.", Now, pictures).Value;
    }
}
