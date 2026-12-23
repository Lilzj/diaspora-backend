using Diaspora.Application.Identity.Legal;
using Diaspora.Domain.Identity.Agreements;
using Diaspora.Domain.Identity.Repositories;
using Diaspora.Persistence;
using Diaspora.Persistence.Identity.Repositories;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Diaspora.IntegrationTests.Common;

/// <summary>
/// The same host, with a Terms and a Privacy Policy that a test can publish (23 Dec 2026).
/// <para>
/// The texts that ship are drafts, and a draft asks nobody, so no other host has a member with something waiting.
/// Only the texts are the test's. Which one applies and who is asked is decided by the platform's own rules.
/// </para>
/// </summary>
public sealed class LegalTextsWebApplicationFactory : CustomWebApplicationFactory
{
    private int _latePresses;

    public PublishedTexts Texts { get; } = new();

    /// <summary>
    /// Makes the next look at a member's records come back empty, as it does for the second of two presses when
    /// the first is saved a moment later.
    /// </summary>
    public void LetTheNextPressComeLate() => Interlocked.Exchange(ref _latePresses, 1);

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        base.ConfigureWebHost(builder);

        builder.ConfigureServices(services =>
        {
            services.Replace(ServiceDescriptor.Singleton<ILegalTexts>(Texts));
            services.Replace(ServiceDescriptor.Scoped<IMemberAgreementRepository>(provider => new LateReader(
                new MemberAgreementRepository(provider.GetRequiredService<DiasporaDbContext>()),
                () => Interlocked.Exchange(ref _latePresses, 0) == 1)));
        });
    }

    /// <summary>The texts a test has published, with the platform's rules over them.</summary>
    public sealed class PublishedTexts : ILegalTexts
    {
        private readonly RealTime _clock = new();
        private volatile LegalTexts _texts;

        public PublishedTexts()
        {
            _texts = new LegalTexts([], _clock);
        }

        /// <summary>From now on these are all the texts there are.</summary>
        public void Are(params LegalText[] texts) => _texts = new LegalTexts(texts, _clock);

        public static LegalText Terms(string version, bool draft = false, bool asks = true) =>
            Text(MemberAgreement.Documents.Terms, "Terms of Service", version, draft, asks);

        public static LegalText Privacy(string version, bool draft = false, bool asks = true) =>
            Text(MemberAgreement.Documents.Privacy, "Privacy Policy", version, draft, asks);

        public IReadOnlyList<LegalText> Current() => _texts.Current();

        public LegalText? Find(string document, string version) => _texts.Find(document, version);

        public IReadOnlyList<LegalText> WaitingFor(IReadOnlyCollection<MemberAgreement> agreed) =>
            _texts.WaitingFor(agreed);

        private static LegalText Text(string document, string title, string version, bool draft, bool asks) => new()
        {
            Document = document,
            Title = title,
            Version = version,
            IsDraft = draft,
            MustBeAccepted = asks,
            Introduction = $"The {title} of {version}.",
            Sections = [new LegalTextSection { Heading = "A heading", Paragraphs = ["A paragraph."] }]
        };

        private sealed class RealTime : IClock
        {
            public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;

            public DateTimeOffset Now(string timeZoneId) =>
                TimeZoneInfo.ConvertTime(UtcNow, TimeZoneInfo.FindSystemTimeZoneById(timeZoneId));
        }
    }

    private sealed class LateReader(IMemberAgreementRepository records, Func<bool> isLate) : IMemberAgreementRepository
    {
        public Task AddAsync(MemberAgreement agreement, CancellationToken cancellationToken = default) =>
            records.AddAsync(agreement, cancellationToken);

        public async Task<IReadOnlyList<MemberAgreement>> ListByUserAsync(
            UserId userId, CancellationToken cancellationToken = default) =>
            isLate() ? [] : await records.ListByUserAsync(userId, cancellationToken);

        public void Forget(MemberAgreement agreement) => records.Forget(agreement);
    }
}
