using Diaspora.Modules.Recommendations.Domain.Enums;
using Diaspora.Modules.Recommendations.Domain.Identifiers;
using Diaspora.Modules.Recommendations.Domain.Preferences;
using Diaspora.Modules.Recommendations.Domain.Profiles;
using Diaspora.Modules.Recommendations.Domain.Signals;
using Diaspora.Modules.Recommendations.Infrastructure.Personalization;
using Diaspora.Modules.Recommendations.Infrastructure.Signals;
using Diaspora.Modules.Recommendations.Options;
using Diaspora.SharedKernel.Identity;
using Diaspora.UnitTests.Common;
using Diaspora.UnitTests.Recommendations.TestData;
using FluentAssertions;
using NSubstitute;
using Xunit;

namespace Diaspora.UnitTests.Recommendations;

/// <summary>What a profile makes of the signals recorded about a member.</summary>
public sealed class ProfileBuilderTests
{
    /// <summary>
    /// A kind of signal that the builder does not name is read as something the member likes. This one says how
    /// far they had got with joining, so it is named, and only counted (23 Dec 2026).
    /// </summary>
    [Theory]
    [InlineData("incomplete")]
    [InlineData("complete")]
    public async Task How_far_somebody_had_got_with_joining_is_not_one_of_their_interests(string recorded)
    {
        var member = UserId.New();
        var profile = PersonalizationProfile.Open(PersonalizationProfileId.New(), member, RecommendationTestData.Now);

        var profiles = Substitute.For<IPersonalizationProfileRepository>();
        profiles.GetOrCreateAsync(member, Arg.Any<CancellationToken>()).Returns(profile);

        var signals = Substitute.For<ISignalRepository>();
        signals.ListUnprocessedAsync(member, Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(
        [
            UserSignal.Record(
                UserSignalId.New(),
                member,
                SignalKind.Onboarding,
                SignalSource.Identity,
                1m,
                RecommendationTestData.Now,
                RecommendationTestData.Now,
                TimeSpan.FromDays(365),
                key: recorded)
        ]);

        var builder = new DefaultPersonalizationProfileBuilder(
            profiles,
            Substitute.For<IPersonalizationPreferenceRepository>(),
            signals,
            new DefaultSignalWeightPolicy(),
            new FakeGuidGenerator(),
            new FakeClock(RecommendationTestData.Now),
            Microsoft.Extensions.Options.Options.Create(new RecommendationOptions()));

        var built = await builder.BuildIncrementalAsync(member);

        built.SignalCount.Should().Be(1);
        built.Interests.Should().BeEmpty();
    }
}
