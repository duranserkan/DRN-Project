using Microsoft.AspNetCore.Identity;

namespace Sample.Domain.SampleIdentity.Users;

public interface IUserAdminRepository
{
    Task<bool> IsInitialSetupCompleteAsync(CancellationToken cancellationToken = default);

    Task<IdentityResult> CreateRegistrationAsync(SampleUser user, CancellationToken cancellationToken = default);

    Task<SampleUser?> GetOrCreateInitialUserAsync(string email, CancellationToken cancellationToken = default);

    Task<IdentityResult> ConfirmRegistrationAsync(SampleUser user, string code, CancellationToken cancellationToken = default);

    Task<bool> IsCredentialCurrentAsync(SampleUser user, string? generation, CancellationToken cancellationToken = default);

    Task GrantInitialSystemAdminAsync(SampleUser user, CancellationToken cancellationToken = default);
}
