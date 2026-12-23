using Diaspora.Contracts.Identity.V1;
using Diaspora.Infrastructure.Identity.EmailVerification;
using Diaspora.Application.Identity.Abstractions;
using Diaspora.Application.Identity.Access;
using Diaspora.Application.Identity.Administration;
using Diaspora.Application.Identity.Authorization;
using Diaspora.Application.Identity.Legal;
using Diaspora.Application.Identity.Services;
using Diaspora.Infrastructure.Identity.Auditing;
using Diaspora.Infrastructure.Identity.Authorization;
using Diaspora.Infrastructure.Identity.Events;
using Diaspora.Infrastructure.Identity.FeatureGates;
using Diaspora.Infrastructure.Identity.Hosting;
using Diaspora.Infrastructure.Identity.Localization;
using Diaspora.Infrastructure.Identity.Options;
using Diaspora.Infrastructure.Identity.Otp;
using Diaspora.Infrastructure.Identity.Passwords;
using Diaspora.Infrastructure.Identity.Policies;
using Diaspora.Infrastructure.Identity.Security;
using Diaspora.Infrastructure.Identity.Tokens;
using Diaspora.Platform.Messaging;
using Diaspora.Platform.Operations.Policies;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.Platform.Services.Abstractions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Diaspora.Infrastructure.Identity;

/// <summary>
/// Registers the identity module's application services and infrastructure adapters.
/// <para>
/// Two of these registrations deliberately replace platform kernel defaults. B1 shipped
/// <c>DefaultPermissionService</c> and <c>DefaultFeatureGateService</c>, both of which
/// return true for everything — placeholders that were correct while no identity existed
/// and are dangerous once one does. <c>Replace</c> rather than <c>Add</c> makes the
/// substitution explicit and fails loudly if the shape of the contract ever changes.
/// </para>
/// </summary>
public static class IdentityInfrastructureRegistration
{
    public static IServiceCollection AddIdentityInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        AddOptions(services, configuration);

        // ─── Application services (pure orchestration, no infrastructure) ───
        services.AddSingleton<IFeatureAccessResolver, FeatureAccessResolver>();
        services.AddSingleton<IPermissionResolver, PermissionResolver>();
        services.AddSingleton<IAccessGateway, AccessGateway>();

        // The Terms and the Privacy Policy ship inside the platform, so they are read once.
        services.AddSingleton<ILegalTexts>(provider =>
            new LegalTexts(EmbeddedLegalTexts.Read(), provider.GetRequiredService<IClock>()));

        services.AddScoped<IOtpChallengeService, OtpChallengeService>();

        // BSEC-007. Registered here beside the OTP service it builds on, and NOT optional: the
        // step-up gate resolves it with GetRequiredService, so a host that composes Identity
        // without this line refuses every guarded command rather than admitting them.
        services.AddScoped<IStepUpService, StepUpService>();
        services.AddScoped<ITokenIssuanceService, TokenIssuanceService>();
        services.AddScoped<ISessionRevocationService, SessionRevocationService>();
        services.AddScoped<IDeviceRegistrationService, DeviceRegistrationService>();

        // Staff acting on accounts (7 Nov 2026): who may act on whom, what an action does, and the
        // actions a second member of staff confirms.
        services.AddScoped<StaffAuthority>();
        services.AddScoped<AccountActionExecutor>();
        services.AddScoped<AccountActionProposals>();

        // Trust asks who suspended a member when they appeal it (7 Nov 2026).
        services.AddScoped<IAccountSuspensionRecord, AccountSuspensionRecord>();

        // Recommendations asks whether somebody has finished joining (23 Dec 2026).
        services.AddScoped<IMemberOnboarding, MemberOnboarding>();

        // Ends dated suspensions when their date passes; nothing did before 7 Nov 2026.
        services.AddHostedService<SuspensionExpirySweep>();

        // Erases accounts whose deletion has come due, after the wait the member could cancel it in
        // (21 Dec 2026).
        services.AddHostedService<AccountErasureSweep>();

        // The same sweep deletes what an erasure keeps for complaints once its twelve months are over
        // (23 Dec 2026). Said here so that the privacy audit does not report that period as kept by nobody.
        services.AddSingleton(new RetentionKeptElsewhere(OperationalPolicyNames.Recovery.TrustComplaints));

        // ─── Infrastructure adapters ────────────────────────────────────────
        services.AddSingleton<IPasswordHasher, PbkdfPasswordHasher>();
        services.AddSingleton<IAccessTokenIssuer, JwtAccessTokenIssuer>();
        services.AddSingleton<IRefreshTokenIssuer, RefreshTokenIssuer>();

        // IServiceTokenIssuer is deliberately not registered (BSEC-013, 18 Nov 2026). Nothing in
        // this platform mints a service token: the Trust Engine runs outside the process and signs
        // its own with the shared key, so the registration had no caller and existed only as a way
        // to obtain a principal that skips every live-state check. Validation of service tokens is
        // unchanged and still exercised. Both the interface and the implementation carry
        // [Obsolete(error: true)] under DSP7001; an architecture rule asserts this line stays gone.
        services.AddSingleton<IOtpCodeGenerator, SecureOtpCodeGenerator>();
        services.AddSingleton<IIdentityPolicyProvider, IdentityPolicyProvider>();

        // Somebody who was suspended and deleted their account cannot open another with the same address
        // or number for a while (23 Dec 2026). What is kept of those is a code nobody can turn back.
        services.AddSingleton<IContactFingerprinter, HmacContactFingerprinter>();
        services.AddScoped<BannedContactCheck>();

        // Wrong passwords for addresses with no account count down like an account's, so the count
        // cannot tell anyone who is registered. Singleton: the count is the process's memory.
        services.AddSingleton<IUnknownAddressSignInAttempts, InMemoryUnknownAddressSignInAttempts>();

        services.AddScoped<IPasswordPolicy, ConfigurablePasswordPolicy>();
        services.AddScoped<IOtpDeliveryService, LoggingOtpDeliveryService>();

        // Email verification links: signed with a key derived from the JWT key, so nothing new
        // to configure. The sender is a placeholder the email adapter replaces when Resend is set.
        services.AddSingleton<IEmailVerificationLinks, EmailVerificationLinks>();
        services.AddScoped<IEmailVerificationSender, UnconfiguredEmailVerificationSender>();

        // Moving the sign-in address: its own signer and its own sender port, unconfigured until the
        // email adapter replaces it.
        services.AddSingleton<IEmailChangeLinks, EmailChangeLinks>();
        services.AddScoped<IEmailChangeMailer, UnconfiguredEmailChangeMailer>();

        // Moving the phone number: the notices to the account's email address, unconfigured until
        // the email adapter replaces it. The code itself goes through the OTP transport above.
        services.AddScoped<IPhoneChangeMailer, UnconfiguredPhoneChangeMailer>();

        // Deleting the account: the notices to the account's confirmed address, unconfigured until the
        // email adapter replaces it. The deletion goes ahead either way.
        services.AddScoped<IAccountDeletionMailer, UnconfiguredAccountDeletionMailer>();
        services.AddScoped<ILocalizedMessageProvider, LocalizedMessageProvider>();
        services.AddScoped<ISecurityEventWriter, SecurityEventWriter>();
        services.AddScoped<IIdentityAuditWriter, IdentityAuditWriter>();
        services.AddScoped<IIntegrationEventPublisher, MediatRIntegrationEventPublisher>();

        // ─── Platform kernel contracts now backed by real identity ──────────
        services.Replace(ServiceDescriptor.Scoped<IPermissionService, ClaimsPermissionService>());
        services.Replace(ServiceDescriptor.Scoped<IFeatureGateService, AccessStateFeatureGateService>());

        return services;
    }

    private static void AddOptions(IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<JwtOptions>()
            .Bind(configuration.GetSection(JwtOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddOptions<RefreshTokenOptions>()
            .Bind(configuration.GetSection(RefreshTokenOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddOptions<OtpOptions>()
            .Bind(configuration.GetSection(OtpOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddOptions<PasswordPolicyOptions>()
            .Bind(configuration.GetSection(PasswordPolicyOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddOptions<LockoutOptions>()
            .Bind(configuration.GetSection(LockoutOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddOptions<IdentityModuleOptions>()
            .Bind(configuration.GetSection(IdentityModuleOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        // Resolves the Development signing key into JwtOptions before anything reads it.
        // Registered as a post-configure so it runs ahead of validation and ahead of every
        // consumer, which is what makes the resolved key single-source-of-truth: the access
        // token issuer, the service token issuer, the bearer validator and the OTP code
        // generator all read the same value. A second fallback elsewhere would recreate the
        // defect where a token could be validated but never issued.
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<Microsoft.Extensions.Options.IPostConfigureOptions<JwtOptions>,
                JwtDevelopmentSigningKeyResolver>());

        // Cross-cutting checks the data annotations cannot express — a weak signing key,
        // or OTP codes being logged outside Development.
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<Microsoft.Extensions.Options.IValidateOptions<JwtOptions>,
                JwtOptionsValidator>());

        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<Microsoft.Extensions.Options.IValidateOptions<IdentityModuleOptions>,
                IdentityModuleOptionsValidator>());
    }
}
