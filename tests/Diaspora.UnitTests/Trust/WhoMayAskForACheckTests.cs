using Diaspora.Modules.Trust.Domain;
using Diaspora.Modules.Trust.Extensibility;
using Diaspora.Modules.Trust.Extensibility.Handlers;
using FluentAssertions;
using Xunit;

namespace Diaspora.UnitTests.Trust;

/// <summary>Who may open each kind of check: the member, or Identity about something it saw them confirm.</summary>
public sealed class WhoMayAskForACheckTests
{
    private static readonly VerificationTypeHandlerRegistry Handlers = new(
        typeof(VerificationTypeHandlerBase).Assembly.GetTypes()
            .Where(type => !type.IsAbstract && type.IsAssignableTo(typeof(IVerificationTypeHandler)))
            .Select(type => (IVerificationTypeHandler)Activator.CreateInstance(type)!));

    public static TheoryData<VerificationType> EveryKind => [.. Enum.GetValues<VerificationType>()];

    [Theory]
    [MemberData(nameof(EveryKind))]
    public void Every_kind_says_who_may_ask_for_it(VerificationType kind)
    {
        var handler = Handlers.For(kind);

        handler.Should().NotBeNull("a kind without a handler can be asked for by nobody");
        handler!.WhoMayAsk.Should().BeDefined();
    }

    /// <summary>The refusal names these two, so a third needs words of its own.</summary>
    [Fact]
    public void Identity_vouches_for_a_phone_number_and_an_email_address() =>
        KindsWhere(handler => handler.WhoMayAsk == VerificationAsker.IdentityModule)
            .Should().BeEquivalentTo([VerificationType.Phone, VerificationType.Email]);

    [Fact]
    public void Nothing_a_member_asks_for_is_approved_without_a_reviewer() =>
        KindsWhere(handler => handler.WhoMayAsk == VerificationAsker.Member && handler.SupportsAutomaticApproval)
            .Should().BeEmpty();

    private static IEnumerable<VerificationType> KindsWhere(Func<IVerificationTypeHandler, bool> matches) =>
        Handlers.SupportedTypes.Where(kind => matches(Handlers.For(kind)!));
}
