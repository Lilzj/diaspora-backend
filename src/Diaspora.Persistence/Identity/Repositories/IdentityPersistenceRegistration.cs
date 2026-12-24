using Diaspora.Domain.Identity.Repositories;
using Microsoft.Extensions.DependencyInjection;

namespace Diaspora.Persistence.Identity.Repositories;

/// <summary>
/// Registers the identity repositories. Called from the identity platform module so the
/// composition root does not have to know each repository individually.
/// </summary>
public static class IdentityPersistenceRegistration
{
    public static IServiceCollection AddIdentityPersistence(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        // One repository behind four roles. The erasure sweep's question about due deletions, and the
        // member port's read that finds erased accounts too, are roles of their own (21 Dec 2026),
        // because the user repository is at the ceiling for one. So is the list of everybody whose
        // deletion is scheduled (23 Dec 2026).
        services.AddScoped<UserRepository>();
        services.AddScoped<IUserRepository>(provider => provider.GetRequiredService<UserRepository>());
        services.AddScoped<IDueAccountDeletions>(provider => provider.GetRequiredService<UserRepository>());
        services.AddScoped<ILeavingAccounts>(provider => provider.GetRequiredService<UserRepository>());
        services.AddScoped<IErasedAccounts>(provider => provider.GetRequiredService<UserRepository>());
        services.AddScoped<IUserSessionRepository, UserSessionRepository>();
        services.AddScoped<IUserDeviceRepository, UserDeviceRepository>();
        services.AddScoped<IOtpChallengeRepository, OtpChallengeRepository>();
        services.AddScoped<IStepUpGrantRepository, StepUpGrantRepository>();
        services.AddScoped<ISecurityEventRepository, SecurityEventRepository>();
        services.AddScoped<IAccountActionProposalRepository, AccountActionProposalRepository>();
        services.AddScoped<IMemberAgreementRepository, MemberAgreementRepository>();

        // What happens after an erasure (23 Dec 2026): which accounts are gone through again, and which
        // addresses and numbers may not open an account for now.
        services.AddScoped<IErasureFollowUps, ErasureFollowUpRepository>();
        services.AddScoped<IBannedContacts, BannedContactRepository>();

        return services;
    }
}
