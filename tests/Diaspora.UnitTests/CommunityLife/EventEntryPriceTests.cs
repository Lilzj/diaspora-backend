using Diaspora.Modules.CommunityLife.Domain.Errors;
using Diaspora.Modules.CommunityLife.Domain.ValueObjects;
using Diaspora.SharedKernel.Results;
using FluentAssertions;
using Xunit;

namespace Diaspora.UnitTests.CommunityLife;

/// <summary>What an event may say that it costs (1 Jan 2027).</summary>
public sealed class EventEntryPriceTests
{
    private static Result<EventAudience> Priced(decimal? price, string? currency = "MUR", bool isFree = false) =>
        EventAudience.Create(isFree: isFree, entryPrice: price, entryCurrency: currency);

    [Theory]
    [InlineData("0.01")]
    [InlineData("500")]
    [InlineData("999999999.99")]
    public void A_price_is_kept_with_its_currency(string price)
    {
        var amount = decimal.Parse(price, System.Globalization.CultureInfo.InvariantCulture);

        var audience = Priced(amount, " mur ").Value;

        audience.IsFree.Should().BeFalse();
        audience.EntryPrice.Should().Be(amount);
        audience.EntryCurrency.Should().Be("MUR");
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    public void Without_one_it_is_paid_at_the_door_and_has_no_currency(int? price)
    {
        var audience = Priced(price).Value;

        audience.IsFree.Should().BeFalse();
        audience.EntryPrice.Should().BeNull();
        audience.EntryCurrency.Should().BeNull();
    }

    [Theory]
    [InlineData("-0.01")]
    [InlineData("1000000000")]
    public void A_price_below_nought_or_above_the_most_is_refused(string price) =>
        Priced(decimal.Parse(price, System.Globalization.CultureInfo.InvariantCulture)).Error
            .Should().Be(CommunityLifeErrors.EntryPriceInvalid);

    [Fact]
    public void A_free_event_has_no_price()
    {
        Priced(500m, isFree: true).Error.Should().Be(CommunityLifeErrors.EntryPriceOnFreeEvent);
        Priced(0m, isFree: true).Value.Should().Be(EventAudience.Default);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("MU")]
    [InlineData("RUPEES")]
    [InlineData("M1R")]
    [InlineData("МUR")] // The first letter is Cyrillic.
    public void A_price_needs_a_currency(string? currency) =>
        Priced(500m, currency).Error.Should().Be(CommunityLifeErrors.EntryCurrencyInvalid);

    [Fact]
    public void Two_that_cost_something_else_are_not_the_same()
    {
        Priced(500m).Value.Should().Be(Priced(500m).Value);
        Priced(500m).Value.Should().NotBe(Priced(501m).Value);
        Priced(500m).Value.Should().NotBe(Priced(500m, "GBP").Value);
    }

    [Fact]
    public void A_copy_says_all_of_it_and_is_another_one()
    {
        var audience = EventAudience.Create(true, true, true, false, "White", "Ramp at the side.", 500m, "MUR").Value;

        var copy = audience.Copy();

        copy.Should().Be(audience).And.NotBeSameAs(audience);
    }
}
