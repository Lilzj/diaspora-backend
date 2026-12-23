using Diaspora.Contracts.Media.V1;
using Diaspora.Modules.Media.Extensibility.Access;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Xunit;

namespace Diaspora.UnitTests.Media;

/// <summary>What the policies for the files on a page have in common, whichever module the page belongs to.</summary>
public sealed class PageMediaPolicyTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task It_says_yes_or_nothing_and_never_no(bool isShown)
    {
        var decision = await new SomePagePolicy(isShown).EvaluateAsync(Asking(MediaAccessLevel.Read));

        (decision.Allowed is true).Should().Be(isShown);
        decision.IsDenial.Should().BeFalse("it would also reach a link that somebody was rightly given");
    }

    [Fact]
    public async Task What_was_sent_in_to_be_checked_stays_closed_whatever_the_page_shows()
    {
        var policy = new SomePagePolicy(isShown: true);

        (await policy.EvaluateAsync(
            Asking(MediaAccessLevel.Read) with { Role = MediaReferenceRoles.VerificationEvidence }))
            .IsAbstention.Should().BeTrue();
    }

    [Theory]
    [InlineData(MediaAccessLevel.Manage)]
    [InlineData(MediaAccessLevel.Own)]
    public async Task Reading_a_page_is_no_reason_to_change_its_pictures(MediaAccessLevel level)
    {
        var policy = new SomePagePolicy(isShown: true);

        (await policy.EvaluateAsync(Asking(level))).IsAbstention.Should().BeTrue();
        policy.TimesAsked.Should().Be(0);
    }

    private static MediaAccessRequest Asking(MediaAccessLevel level) => new()
    {
        Caller = UserId.New(),
        MediaId = MediaId.New(),
        OwnerType = MediaOwnerType.Event,
        OwnerId = Guid.NewGuid(),
        Role = MediaReferenceRoles.Gallery,
        RequestedLevel = level,
        UploadedBy = UserId.New()
    };

    private sealed class SomePagePolicy(bool isShown) : PageMediaPolicy
    {
        public int TimesAsked { get; private set; }

        public override MediaOwnerType OwnerType => MediaOwnerType.Event;

        protected override Task<bool> IsShownToCallerAsync(
            MediaAccessRequest request, CancellationToken cancellationToken)
        {
            TimesAsked++;

            return Task.FromResult(isShown);
        }
    }
}
