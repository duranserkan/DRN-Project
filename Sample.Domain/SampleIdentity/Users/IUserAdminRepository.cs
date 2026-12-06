using Microsoft.AspNetCore.Identity;

namespace Sample.Domain.SampleIdentity.Users;

public interface IUserAdminRepository
{
    Task<bool> IsInitialSetupCompleteAsync();

    Task<IdentityResult> CreateRegistrationAsync(SampleUser user, string password);

    Task<SampleUser?> GetOrCreateInitialUserAsync(string email);

    Task<IdentityResult> ConfirmInitialUserAsync(SampleUser user, string code);

    Task<bool> IsCredentialCurrentAsync(SampleUser user, string? generation);

    Task GrantInitialSystemAdminAsync(SampleUser user);
}
