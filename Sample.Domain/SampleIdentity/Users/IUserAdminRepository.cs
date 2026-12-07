using Microsoft.AspNetCore.Identity;

namespace Sample.Domain.SampleIdentity.Users;

public interface IUserAdminRepository
{
    Task<bool> IsInitialSetupCompleteAsync(CancellationToken cancellationToken = default);

    Task<IdentityResult> CreateRegistrationAsync(SampleUser user, string password, CancellationToken cancellationToken = default);

    Task<SampleUser?> GetOrCreateInitialUserAsync(string email, CancellationToken cancellationToken = default);

    Task<IdentityResult> ConfirmInitialUserAsync(SampleUser user, string code, CancellationToken cancellationToken = default);

    Task<bool> IsCredentialCurrentAsync(SampleUser user, string? generation, CancellationToken cancellationToken = default);

    Task GrantInitialSystemAdminAsync(SampleUser user, CancellationToken cancellationToken = default);
}
