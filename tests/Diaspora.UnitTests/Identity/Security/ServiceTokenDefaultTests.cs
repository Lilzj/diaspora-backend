using Diaspora.Infrastructure.Identity.Options;
using FluentAssertions;
using Xunit;

namespace Diaspora.UnitTests.Identity.Security;

/// <summary>
/// BSEC-013: a service token is refused unless a deployment turns them on.
/// <para>
/// The integration suite turns them on to reach verified members, and <c>ServiceTokenRefusalTests</c>
/// runs a host that leaves the setting unwritten. This pins what "unwritten" means, so the refusal a
/// deployment gets is the type's default and not a value somebody remembered to write.
/// </para>
/// </summary>
public sealed class ServiceTokenDefaultTests
{
    [Fact]
    public void A_service_token_is_refused_unless_a_deployment_turns_them_on() =>
        new JwtOptions().AcceptServiceTokens.Should().BeFalse();
}
