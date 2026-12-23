using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Diaspora.Contracts.Notifications.V1;
using Diaspora.Modules.Notifications.Extensibility.Catalog;
using Diaspora.Modules.Notifications.Extensibility.Channels;
using Diaspora.Modules.Notifications.Extensibility.Routing;
using Diaspora.Modules.Notifications.Infrastructure.Channels;
using Diaspora.Push.Firebase;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Diaspora.UnitTests.Notifications;

/// <summary>
/// Which of the app's Android channels a push arrives in, read from what is sent to Firebase — 23 Dec 2026.
/// Every push named "General", so a member who had switched "Messages" off went on getting them.
/// </summary>
public sealed class AndroidChannelTests
{
    /// <summary>
    /// Every category the platform declares or pushes about, and the channel the owner chose for it.
    /// <para>
    /// The ids are written out because nothing here can see the app. <c>push-channels.test.ts</c> in
    /// <c>diaspora-app</c> holds the same ones: a change here is a change there.
    /// </para>
    /// </summary>
    private static readonly Dictionary<string, string> Channels = new()
    {
        ["messages"] = "messages",

        ["security"] = "account",
        ["moderation"] = "account",
        ["trust"] = "account",

        ["billing"] = "billing",

        ["jobs"] = "listings",
        ["housing"] = "listings",
        ["marketplace"] = "listings",

        ["community"] = "community",
        ["organizations"] = "community",
        ["events"] = "community",

        ["alerts"] = "default",
        ["automation.personal"] = "default",
        ["automation.reminder"] = "default",
        ["following"] = "default",
        ["guides"] = "default",
        ["integrations"] = "default",
        ["learning"] = "default",
        ["platform"] = "default",
        ["provider"] = "default",
        ["reviews"] = "default",
        ["updates"] = "default"
    };

    private static readonly ServiceAccountKey Key = NewKey();

    public static TheoryData<string, string> Categories
    {
        get
        {
            var data = new TheoryData<string, string>();

            foreach (var (category, channel) in Channels)
            {
                data.Add(category, channel);
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(Categories))]
    public async Task A_push_arrives_in_the_channel_of_its_kind(string category, string channel) =>
        (await ChannelOfAsync(Push(category))).Should().Be(channel);

    /// <summary>One message that waited keeps its own category, which would send it to that kind's channel.</summary>
    [Theory]
    [InlineData("platform")]
    [InlineData("community")]
    [InlineData("trust")]
    public async Task The_daily_push_has_a_channel_of_its_own(string category) =>
        (await ChannelOfAsync(Push(category) with { IsDigest = true })).Should().Be("digest");

    [Fact]
    public async Task A_kind_nobody_has_placed_is_still_shown() =>
        (await ChannelOfAsync(Push("a-category-added-later"))).Should().Be("default");

    /// <summary>One that is missing would arrive in "General" without anybody having decided it.</summary>
    [Fact]
    public void Every_category_has_been_given_a_channel()
    {
        var declared = Contributed<INotificationCategoryContributor>()
            .SelectMany(contributor => contributor.GetCategories())
            .Select(category => category.Key);

        var pushed = Contributed<INotificationRuleContributor>()
            .SelectMany(contributor => contributor.GetRules())
            .Where(rule => rule.Channels.Contains(NotificationChannelKind.Push))
            .Select(rule => rule.CategoryKey);

        declared.Union(pushed).Should().BeEquivalentTo(Channels.Keys);
    }

    /// <summary>What every module contributes, one that is added later included.</summary>
    private static IEnumerable<T> Contributed<T>() =>
        Directory.EnumerateFiles(AppContext.BaseDirectory, "Diaspora.Modules.*.dll")
            .Select(file => Assembly.Load(Path.GetFileNameWithoutExtension(file)))
            .SelectMany(assembly => assembly.GetExportedTypes())
            .Where(type => type is { IsClass: true, IsAbstract: false } && typeof(T).IsAssignableFrom(type))
            .Select(type => (T)Activator.CreateInstance(type)!);

    private static NotificationChannelRequest Push(string category) => new()
    {
        NotificationId = NotificationId.New(),
        RecipientUserId = UserId.New(),
        CategoryKey = category,
        Priority = NotificationPriority.Normal,
        TemplateKey = "test",
        Title = "A title",
        Body = "A body",
        Language = "en",
        Format = ContentFormat.Plain,
        Endpoints = [new ChannelEndpoint { EndpointId = Guid.NewGuid(), Address = "phone", Platform = "Android" }],
        Attempt = 1
    };

    private static async Task<string?> ChannelOfAsync(NotificationChannelRequest push)
    {
        var firebase = new FirebaseStub();
        using var http = new HttpClient(firebase);
        using var credential = new ServiceAccountCredential(Key, http);

        var channel = new PushNotificationChannel(
            new CloudMessagingPushSender(credential, http, NullLogger<CloudMessagingPushSender>.Instance),
            NullLogger<PushNotificationChannel>.Instance);

        (await channel.SendAsync(push)).Succeeded.Should().BeTrue();

        using var sent = JsonDocument.Parse(firebase.Sent);

        return sent.RootElement.GetProperty("message").GetProperty("android").GetProperty("notification")
            .GetProperty("channel_id").GetString();
    }

    private static ServiceAccountKey NewKey()
    {
        using var rsa = RSA.Create(2048);

        return new ServiceAccountKey
        {
            ProjectId = "test",
            ClientEmail = "push@diaspora.test",
            PrivateKey = rsa.ExportPkcs8PrivateKeyPem()
        };
    }

    /// <summary>Hands out an access token, then accepts the push and keeps what it was sent.</summary>
    private sealed class FirebaseStub : HttpMessageHandler
    {
        public string Sent { get; private set; } = string.Empty;

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri?.Host != "fcm.googleapis.com")
            {
                return Answer("""{"access_token":"test","expires_in":3600}""");
            }

            Sent = await request.Content!.ReadAsStringAsync(cancellationToken);

            return Answer("""{"name":"projects/test/messages/1"}""");
        }

        private static HttpResponseMessage Answer(string json) =>
            new(HttpStatusCode.OK) { Content = new StringContent(json) };
    }
}
