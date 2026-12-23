using Diaspora.Contracts.Notifications.V1;
using Diaspora.Modules.Notifications.Application.Digests;
using Diaspora.Modules.Notifications.Application.Services;
using Diaspora.Modules.Notifications.Catalog.Rules;
using Diaspora.Modules.Notifications.Catalog.Templates;
using Diaspora.Modules.Notifications.Domain.Digests;
using Diaspora.Modules.Notifications.Domain.Enums;
using Diaspora.Modules.Notifications.Domain.Identifiers;
using Diaspora.Modules.Notifications.Domain.Templates;
using Diaspora.Modules.Notifications.Domain.ValueObjects;
using Diaspora.Modules.Notifications.Extensibility.Caching;
using Diaspora.Modules.Notifications.Extensibility.Channels;
using Diaspora.Modules.Notifications.Infrastructure.DeepLinks;
using Diaspora.Modules.Notifications.Infrastructure.Hosting;
using Diaspora.Modules.Notifications.Infrastructure.Templates;
using Diaspora.Modules.Notifications.Options;
using Diaspora.SharedKernel.Identity;
using Diaspora.UnitTests.Common;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace Diaspora.UnitTests.Notifications;

/// <summary>
/// The words of a member's daily push, and where it leads — 22 Dec 2026. These render the template the
/// catalogue seeds, not a copy of it.
/// </summary>
public sealed class DigestPushWriterTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 8, 0, 0, TimeSpan.Zero);

    private readonly INotificationTemplateRepository _templates = Substitute.For<INotificationTemplateRepository>();

    public DigestPushWriterTests()
    {
        var seed = new PlatformNotificationTemplateContributor().GetTemplates()
            .Single(template => template.Key == NotificationTemplateKeys.Digest);

        var published = new NotificationTemplateSeedAssembler(
            NullLogger<NotificationTemplateSeedAssembler>.Instance).Build(seed, new FakeGuidGenerator(), Now);

        _templates.FindPublishedAsync(NotificationTemplateKeys.Digest, Arg.Any<CancellationToken>())
            .Returns(published);
    }

    [Theory]
    [InlineData(2, "en", "2 new notifications", "New match for Bicycles, and 1 more.")]
    [InlineData(5, "en", "5 new notifications", "New match for Bicycles, and 4 more.")]
    [InlineData(2, "fr", "2 nouvelles notifications", "New match for Bicycles, et 1 autre.")]
    [InlineData(5, "fr", "5 nouvelles notifications", "New match for Bicycles, et 4 autres.")]
    public async Task Several_messages_are_counted_and_the_newest_is_named(
        int messages, string language, string title, string body)
    {
        var push = await WriteAsync(Digest(messages, language));

        push.Title.Should().Be(title);
        push.Body.Should().Be(body);
        push.Language.Should().Be(language);
    }

    /// <summary>The digest keeps fifty of them, and the member has more than that to read.</summary>
    [Fact]
    public async Task All_of_them_are_counted_when_there_are_more_than_a_digest_lists()
    {
        (await WriteAsync(Digest(120))).Title.Should().Be("120 new notifications");
    }

    [Fact]
    public async Task One_message_keeps_its_own_words()
    {
        var push = await WriteAsync(Digest(1));

        push.Title.Should().Be("New match for Bicycles");
        push.Body.Should().Be("Road bike");
        push.CategoryKey.Should().Be("automation");
    }

    /// <summary>The card's own link and buttons belong to one message, and the push stands for them all.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task It_opens_the_inbox(int messages)
    {
        var push = await WriteAsync(Digest(messages));

        push.Route.Should().Be("/notifications");
        push.Actions.Should().BeEmpty();
    }

    /// <summary>A phone shows it more quietly than the rest, and one message's category would not say so.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task It_says_that_it_is_the_daily_push(int messages) =>
        (await WriteAsync(Digest(messages))).IsDigest.Should().BeTrue();

    [Fact]
    public async Task Without_its_template_it_goes_out_in_the_newest_messages_words()
    {
        _templates.FindPublishedAsync(NotificationTemplateKeys.Digest, Arg.Any<CancellationToken>())
            .Returns((NotificationTemplate?)null);

        var push = await WriteAsync(Digest(3));

        push.Title.Should().Be("New match for Bicycles");
        push.Route.Should().Be("/notifications");
        push.IsDigest.Should().BeTrue();
    }

    private Task<NotificationChannelRequest> WriteAsync(NotificationDigest digest)
    {
        var writer = new DigestPushWriter(
            new NotificationTemplateCatalog(
                _templates, Substitute.For<INotificationTemplateCache>(), Options.Create(new NotificationOptions())),
            new DefaultTemplateRenderer(new DefaultDeepLinkResolver(), new FakeClock(Now)),
            NullLogger<DigestPushWriter>.Instance);

        return writer.WriteAsync(
            new NotificationChannelRequest
            {
                NotificationId = NotificationId.New(),
                RecipientUserId = digest.RecipientUserId,
                CategoryKey = "automation",
                Priority = NotificationPriority.Normal,
                TemplateKey = "automation.saved-search",
                Title = "New match for Bicycles",
                Body = "Road bike",
                Language = "en",
                Format = ContentFormat.Plain,
                Route = "/marketplace/42",
                Actions = [new ChannelAction { Key = "view", Label = "View", Style = "Primary" }],
                Attempt = 1
            },
            digest);
    }

    /// <summary>The newest of them first, as <c>DigestPushWriter</c> names it.</summary>
    private static NotificationDigest Digest(int messages, string language = "en") =>
        NotificationDigest.Assemble(
            NotificationDigestId.New(),
            UserId.New(),
            DigestFrequency.Daily,
            Now.AddDays(-1),
            Now,
            Now,
            Enumerable.Range(0, messages).Select(index => DigestEntry.Create(
                Guid.NewGuid(),
                NotificationId.New(),
                "automation",
                index == 0 ? "New match for Bicycles" : "Somebody replied",
                "Road bike",
                "/marketplace/42",
                Now.AddMinutes(-1 - index))),
            language).Value;
}
