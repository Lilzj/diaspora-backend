using System.Net;
using Diaspora.Api.Hosting;
using Diaspora.Modules.Notifications.Extensibility.DeepLinks;
using Diaspora.Modules.Notifications.Infrastructure.DeepLinks;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Diaspora.ApiTests;

/// <summary>
/// What the pages behind <c>/open</c> say, with and without somewhere to get the app from (22 Dec 2026).
/// <para>
/// The app is in no store yet, so these hold two things at once: nobody is told to install what they cannot
/// get, and the button is there on the day an address is set.
/// </para>
/// </summary>
public sealed class AppOpenPagesTests
{
    private const string Store = "https://play.google.com/store/apps/details?id=com.diaspora.app";

    private const string Code = "0123456789abcdef0123456789abcdef";

    private const string Invitation = "/open/community-life/invitation?code=" + Code;

    [Theory]
    [InlineData(Invitation)]
    [InlineData("/open/profile/trust-center")]
    public async Task With_nowhere_to_get_the_app_nobody_is_told_to_install_it(string path)
    {
        var page = await PageAsync(path, download: null);

        page.Should().Contain("Diaspora app").And.Contain("Android");
        page.Should().NotContainEquivalentOf("install").And.NotContainEquivalentOf("get the app");
        page.Should().NotContain("https://");
    }

    [Theory]
    [InlineData(Invitation)]
    [InlineData("/open/profile/trust-center")]
    public async Task With_an_address_there_is_a_button_for_it(string path) =>
        (await PageAsync(path, Store)).Should().Contain($"<a href=\"{WebUtility.HtmlEncode(Store)}\">Get the app</a>");

    [Theory]
    [InlineData("http://example.org/app")]
    [InlineData("play.google.com/store")]
    [InlineData("javascript:alert(1)")]
    [InlineData("   ")]
    public async Task Anything_but_an_https_address_is_no_address(string setting) =>
        (await PageAsync(Invitation, setting)).Should().Be(await PageAsync(Invitation, download: null));

    [Fact]
    public async Task An_invitation_says_what_it_needs_and_waits_for_a_press()
    {
        var page = await PageAsync(Invitation, Store);

        page.Should().Contain("<title>You have an invitation</title>");
        page.Should().Contain($"<a class=\"button\" href=\"diaspora://community-life/invitation?code={Code}\">");
        page.Should().Contain("create your account");
        page.Should().NotContain(
            "<script", "without the app, an automatic hand-off is an error over the words that say what to do");
    }

    [Fact]
    public async Task Every_other_screen_opens_by_itself()
    {
        var page = await PageAsync("/open/community-life/org/42", download: null);

        page.Should().Contain("<title>Opening Diaspora</title>").And.Contain("<script>");
    }

    private static async Task<string> PageAsync(string path, string? download)
    {
        using var host = await new HostBuilder()
            .ConfigureWebHost(web => web
                .UseTestServer()
                .ConfigureAppConfiguration(settings => settings.AddInMemoryCollection(
                    new Dictionary<string, string?> { ["AppLinks:Android:DownloadUrl"] = download }))
                .ConfigureServices(services =>
                {
                    services.AddRouting();
                    services.AddSingleton<IDeepLinkResolver, DefaultDeepLinkResolver>();
                })
                .Configure(app =>
                {
                    app.UseRouting();
                    app.UseEndpoints(AppOpenPages.Map);
                }))
            .StartAsync();

        var response = await host.GetTestClient().GetAsync(new Uri(path, UriKind.Relative));

        response.StatusCode.Should().Be(HttpStatusCode.OK);

        return await response.Content.ReadAsStringAsync();
    }
}
