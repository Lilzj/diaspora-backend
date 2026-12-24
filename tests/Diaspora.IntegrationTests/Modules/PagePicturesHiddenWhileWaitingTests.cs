using Diaspora.IntegrationTests.Common;
using Xunit;
using static Diaspora.IntegrationTests.Common.PagePicturesTestDriver;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// The pictures on a member's pages while their account waits to be deleted (23 Dec 2026). The pages are hidden, and a
/// picture is no more to be seen than the page it is on.
/// </summary>
[Collection(AssortedCollection.Name)]
public sealed class PagePicturesHiddenWhileWaitingTests : HiddenWhileWaitingTestBase
{
    public PagePicturesHiddenWhileWaitingTests(CustomWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task The_pictures_on_every_page_of_a_member_are_hidden_with_it()
    {
        var owner = await MemberAsync();
        var reader = await MemberAsync();
        var maker = new ListingPerson(owner.Id, "Ama Mensah", owner.Client);
        var places = new Dictionary<string, Func<Task<int>>>(StringComparer.Ordinal);

        foreach (var kind in OpenToAnybody.Concat(OpenToMembers))
        {
            var page = await maker.MakeAsync(kind);

            places[kind] = Opens(reader.Client, page.Path);
            places[$"the picture of the {kind}"] = Opens(reader.Client, $"/api/v1/media/{page.Picture}");
        }

        await HiddenWhileWaitingAsync(owner, places);
    }
}
