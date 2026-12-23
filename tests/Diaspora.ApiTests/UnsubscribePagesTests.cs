using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using Diaspora.Api.Hosting;
using Diaspora.Api.Middleware;
using Diaspora.Domain.Abstractions;
using Diaspora.Modules.Notifications;
using Diaspora.Modules.Notifications.Application.Preferences;
using Diaspora.Modules.Notifications.Contracts.V1.Responses;
using Diaspora.Modules.Notifications.Domain.Errors;
using Diaspora.Observability;
using Diaspora.SharedKernel.Results;
using FluentAssertions;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OpenTelemetry;
using OpenTelemetry.Trace;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Xunit;

namespace Diaspora.ApiTests;

/// <summary>
/// What <c>/unsubscribe/{token}</c> says to a person, to a mail scanner and to a mail provider, and what is kept
/// of the token afterwards (23 Dec 2026).
/// <para>
/// The Notifications module is a stand-in here. <c>UnsubscribeTests</c> in the integration suite follows the link
/// of a real email on the whole host.
/// </para>
/// </summary>
public sealed class UnsubscribePagesTests
{
    private const string Token = "the-members-own-token";
    private const string Address = "/unsubscribe/" + Token;

    [Fact]
    public async Task Opening_it_shows_one_button_and_asks_for_nothing_to_be_changed()
    {
        var notifications = new StandIn();
        using var host = await StartAsync(notifications);

        using var response = await host.GetTestClient().GetAsync(Address);
        var page = await ReadAsync(response);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        page.Should().Contain("<title>Stop these emails?</title>").And.Contain("“Verification”");
        page.Should().Contain($"<form method=\"post\" action=\"{Address}\">").And.Contain(">Unsubscribe</button>");
        page.Should().NotContain("<script", "whatever runs by itself also runs for a mail scanner");
        response.Headers.GetValues("Content-Security-Policy").Should().ContainSingle()
            .Which.Should().Contain("form-action 'self'", "a browser would not send the form otherwise");

        notifications.Asked.Should().Equal(new PreviewUnsubscribeQuery { Token = Token });
    }

    /// <summary>
    /// The button's own form, then what a mail provider sends for its unsubscribe button. RFC 8058 allows it
    /// either form encoding, and forbids an answer that needs a cookie or sends it elsewhere.
    /// </summary>
    [Theory]
    [InlineData("button")]
    [InlineData("one-click")]
    [InlineData("one-click, multipart")]
    public async Task A_post_unsubscribes_at_once(string sender)
    {
        var notifications = new StandIn();
        using var host = await StartAsync(notifications);

        using var body = Body(sender);
        using var response = await host.GetTestClient().PostAsync(Address, body);
        var page = await ReadAsync(response);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.Contains("Set-Cookie").Should().BeFalse();
        page.Should().Contain("<title>You are unsubscribed</title>").And.Contain("“Verification”");
        page.Should().Contain("href=\"diaspora://settings/notifications\"").And.NotContain("<script");

        notifications.Asked.Should().Equal(new RedeemUnsubscribeTokenCommand { Token = Token });
    }

    /// <summary>
    /// Said on opening the page and again on pressing the button, and never with a success code: a mail provider
    /// goes by that when it tells somebody they are unsubscribed.
    /// </summary>
    [Theory]
    [InlineData(NotificationErrorCodes.UnsubscribeTokenInvalid, HttpStatusCode.NotFound, "This link does not work")]
    [InlineData(NotificationErrorCodes.CategoryMandatory, HttpStatusCode.Conflict, "These emails cannot be switched off")]
    [InlineData(NotificationErrorCodes.RateLimited, HttpStatusCode.TooManyRequests, "Please try again in a minute")]
    public async Task What_cannot_be_done_gets_a_page_that_says_so(string code, HttpStatusCode status, string title)
    {
        var refusal = new[]
        {
            NotificationErrors.UnsubscribeTokenInvalid,
            NotificationErrors.CategoryMandatory,
            NotificationErrors.RateLimited
        }.Single(error => error.Code == code);

        using var host = await StartAsync(new StandIn { Refusal = refusal });
        using var button = Body("button");

        foreach (var response in new[]
                 {
                     await host.GetTestClient().GetAsync(Address),
                     await host.GetTestClient().PostAsync(Address, button)
                 })
        {
            using (response)
            {
                var page = await ReadAsync(response);

                response.StatusCode.Should().Be(status);
                page.Should().Contain($"<title>{title}</title>");
                page.Should().NotContain("<form").And.NotContain(code);
            }
        }
    }

    /// <summary>A mail app that breaks a long line can leave any part of the token behind.</summary>
    [Theory]
    [InlineData("/unsubscribe", "")]
    [InlineData("/unsubscribe/", "")]
    [InlineData("/unsubscribe/half/of-it", "half/of-it")]
    public async Task A_link_that_lost_a_part_still_gets_the_page(string address, string token)
    {
        var notifications = new StandIn { Refusal = NotificationErrors.UnsubscribeTokenInvalid };
        using var host = await StartAsync(notifications);

        using var response = await host.GetTestClient().GetAsync(address);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ReadAsync(response)).Should().Contain("This link does not work");
        notifications.Asked.Should().Equal(new PreviewUnsubscribeQuery { Token = token });
    }

    /// <summary>
    /// Somebody who presses twice sends two requests at once. The slower one finds the settings changed, or
    /// already created, under it, and what it asked for is done.
    /// </summary>
    [Theory]
    [InlineData(typeof(ConcurrencyConflictException))]
    [InlineData(typeof(DuplicateRecordException))]
    public async Task The_slower_of_two_presses_is_told_what_the_faster_one_did(Type conflict)
    {
        var notifications = new StandIn();
        notifications.Failures.Enqueue((Exception)Activator.CreateInstance(conflict)!);

        using var host = await StartAsync(notifications);
        using var body = Body("button");
        using var response = await host.GetTestClient().PostAsync(Address, body);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await ReadAsync(response)).Should().Contain("You are unsubscribed");
        notifications.Asked.Should().HaveCount(2);
    }

    /// <summary>
    /// Whoever has the token can switch a member's emails off without signing in, and it stands in the address,
    /// which a log and a trace keep of every request. With every level on, and a request that fails: that writes
    /// more lines about the address than any other.
    /// </summary>
    [Fact]
    public async Task Neither_the_log_nor_a_trace_keeps_the_token()
    {
        var log = new KeptLines();
        var trace = new KeptTrace();
        var notifications = new StandIn();
        notifications.Failures.Enqueue(new InvalidOperationException("The database is away."));

        var settings = new ConfigurationBuilder().Build();

        await using var logger = Observability.DependencyInjection.SerilogFor(settings, "Production")
            .MinimumLevel.Verbose()
            .MinimumLevel.Override("Microsoft", LogEventLevel.Verbose)
            .WriteTo.Sink(log)
            .CreateLogger();

        using (var host = await StartAsync(
                   notifications,
                   builder => builder.UseSerilog(logger),
                   services =>
                   {
                       services.AddObservability(settings);
                       services.ConfigureOpenTelemetryTracerProvider(tracing => tracing.AddProcessor(trace));
                   },
                   app =>
                   {
                       app.UseSerilogRequestLogging(options => options.Logger = logger);
                       app.UseMiddleware<GlobalExceptionHandlingMiddleware>();
                   }))
        {
            using var sent = new HttpRequestMessage(HttpMethod.Post, Address) { Content = Body("one-click") };
            sent.Headers.Add("traceparent", trace.Parent);

            using var response = await host.GetTestClient().SendAsync(sent);

            response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);

            // While the host is still there. It answers first and ends the request after that, and whoever listens
            // to its traces goes when it does.
            var request = await trace.Request.WaitAsync(TimeSpan.FromMinutes(1));
            request.GetTagItem("url.path").Should().Be("/unsubscribe/***");
            request.TagObjects.Select(tag => $"{tag.Key}={tag.Value}").Append(request.DisplayName)
                .Should().NotContain(kept => kept.Contains(Token, StringComparison.Ordinal));
        }

        // Both lines a deployment writes about such a request are there, and say which page it was.
        log.Lines.Should().Contain(line =>
            line.StartsWith("""HTTP "POST" "/unsubscribe/***" responded 500""", StringComparison.Ordinal));
        log.Lines.Should().Contain(line =>
            line.StartsWith("""Unhandled exception on "POST" "/unsubscribe/***" """, StringComparison.Ordinal));
        log.Lines.Should().NotContain(line => line.Contains(Token, StringComparison.Ordinal));
    }

    private static FormUrlEncodedContent Fields(params (string Name, string Value)[] fields) =>
        new(fields.Select(field => KeyValuePair.Create(field.Name, field.Value)));

    private static HttpContent Body(string sender) => sender switch
    {
        "button" => Fields(),
        "one-click" => Fields(("List-Unsubscribe", "One-Click")),
        _ => new MultipartFormDataContent { { new StringContent("One-Click"), "List-Unsubscribe" } }
    };

    private static async Task<string> ReadAsync(HttpResponseMessage response)
    {
        response.Content.Headers.ContentType?.MediaType.Should().Be("text/html");

        return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
    }

    private static Task<IHost> StartAsync(
        StandIn notifications,
        Action<IHostBuilder>? host = null,
        Action<IServiceCollection>? services = null,
        Action<IApplicationBuilder>? middleware = null)
    {
        var builder = new HostBuilder().ConfigureWebHost(web => web
            .UseTestServer()
            .ConfigureServices(registered =>
            {
                registered.AddRouting();
                registered.AddScoped<ISender, Mediator>();
                registered.AddSingleton<IRequestHandler<PreviewUnsubscribeQuery, Result<UnsubscribePreview>>>(notifications);
                registered.AddSingleton<IRequestHandler<RedeemUnsubscribeTokenCommand, Result<UnsubscribeResultResponse>>>(notifications);
                services?.Invoke(registered);
            })
            .Configure(app =>
            {
                middleware?.Invoke(app);
                app.UseRouting();
                app.UseEndpoints(UnsubscribePages.Map);
            }));

        host?.Invoke(builder);

        return builder.StartAsync();
    }

    /// <summary>The Notifications module as these pages see it: it answers as told, and keeps what it was asked.</summary>
    private sealed class StandIn :
        IRequestHandler<PreviewUnsubscribeQuery, Result<UnsubscribePreview>>,
        IRequestHandler<RedeemUnsubscribeTokenCommand, Result<UnsubscribeResultResponse>>
    {
        public ConcurrentQueue<object> Asked { get; } = new();

        public Queue<Exception> Failures { get; } = new();

        public Error? Refusal { get; init; }

        public Task<Result<UnsubscribePreview>> Handle(
            PreviewUnsubscribeQuery request, CancellationToken cancellationToken) =>
            Answer(request, new UnsubscribePreview("Verification"));

        public Task<Result<UnsubscribeResultResponse>> Handle(
            RedeemUnsubscribeTokenCommand request, CancellationToken cancellationToken) =>
            Answer(request, new UnsubscribeResultResponse
            {
                CategoryKey = "trust",
                DisplayName = "Verification",
                ManageRoute = "/settings/notifications"
            });

        private Task<Result<T>> Answer<T>(object request, T answer)
        {
            Asked.Enqueue(request);

            if (Failures.TryDequeue(out var failure))
            {
                throw failure;
            }

            return Task.FromResult(Refusal is { } refusal ? Result.Failure<T>(refusal) : Result.Success(answer));
        }
    }

    /// <summary>Everything the log keeps: each line as it is read, and whatever else is stored with it.</summary>
    private sealed class KeptLines : ILogEventSink
    {
        private readonly ConcurrentQueue<string> _lines = new();

        public IReadOnlyCollection<string> Lines => _lines;

        public void Emit(LogEvent logEvent) => _lines.Enqueue(
            $"{logEvent.RenderMessage(System.Globalization.CultureInfo.InvariantCulture)} "
            + $"[{string.Join(", ", logEvent.Properties.Select(kept => $"{kept.Key}={kept.Value}"))}] "
            + logEvent.Exception);
    }

    /// <summary>
    /// The trace of one request, once it is over. Whoever listens hears every host in the process, those of the
    /// tests running beside this one included, so the request takes a number along to be known by.
    /// </summary>
    private sealed class KeptTrace : BaseProcessor<Activity>
    {
        private readonly ActivityTraceId _number = ActivityTraceId.CreateRandom();

        private readonly TaskCompletionSource<Activity> _request =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>What the request has to say in its <c>traceparent</c> header.</summary>
        public string Parent => $"00-{_number}-{ActivitySpanId.CreateRandom()}-01";

        public Task<Activity> Request => _request.Task;

        public override void OnEnd(Activity data)
        {
            if (data.Kind == ActivityKind.Server && data.TraceId == _number)
            {
                _request.TrySetResult(data);
            }
        }
    }
}
