using DRN.Framework.SharedKernel.Attributes;
using Microsoft.AspNetCore.Identity;

namespace Sample.Domain.SampleIdentity.Users;

public interface IUserProfileRepository
{
    Task<UserProfileEditResult> UpdateUserProfileAsync(UserProfileModel model, SampleUser user, CancellationToken cancellationToken = default);
}

public class UserProfileModel
{
    //todo: evaluate [Personal] and [PersonalData] usage together.
    [Personal, PersonalData]
    public string? PhoneNumber { get; init; } = string.Empty;

    public bool SlimUI { get; init; }
}

public class UserProfileEditResult(IdentityResult identityResult, SampleUser identityUser)
{
    public IdentityResult IdentityResult { get; } = identityResult;
    public SampleUser IdentityUser { get; } = identityUser;
    public bool RequiresNewSignIn { get; init; }
}
