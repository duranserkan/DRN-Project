namespace Sample.Domain.SampleIdentity.Users;

public interface IUserAdminRepository
{
    Task GrantInitialSystemAdminAsync(SampleUser user);
}
