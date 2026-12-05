namespace Sample.Domain.SampleIdentity.Users;

public interface IUserAdminRepository
{
    Task<bool> IsInitialSetupCompleteAsync();

    Task GrantInitialSystemAdminAsync(SampleUser user);
}
