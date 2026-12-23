using Diaspora.IntegrationTests.Common;
using FluentAssertions;
using Xunit;

namespace Diaspora.IntegrationTests.Identity;

/// <summary>
/// Every module there is answers a member who asks for their data or leaves — 23 Dec 2026, when the last of them began
/// to. One that holds nothing says so: a module nobody asked is told to the member as data that stays behind.
/// </summary>
[Collection(IdentityCollection.Name)]
public sealed class EveryModuleAnswersTests : PooledIdentityTestBase
{
    public EveryModuleAnswersTests(CustomWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task No_module_is_left_out_of_a_deletion_or_a_download()
    {
        var member = (await RegisterVerifiedMemberAsync()).Auth.User.Id;

        (await Factory.PreviewAccountErasureAsync(member)).ModulesWithoutErasureProvider.Should().BeEmpty(
            "a new module needs an answer of its own, even if it is that it holds nothing");
        (await Factory.ExportAccountAsync(member)).ModulesWithoutExportProvider.Should().BeEmpty();
    }
}
