using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using DRN.Framework.SharedKernel.Attributes;
using DRN.Framework.Utils.DependencyInjection.Attributes;
using DRN.Framework.Utils.Scope;
using Microsoft.AspNetCore.Identity;
using Sample.Domain.SampleIdentity.Users;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;

namespace Sample.Application.Services.SampleIdentity;

public interface IUserProfileService
{
    Task<UserProfileEditModel> GetUserProfileEditModelAsync(ClaimsPrincipal principal);
    Task<UserProfileEditResult> UpdateUserAsync(UserProfileEditModel editModel, ClaimsPrincipal principal);
}

[Scoped<IUserProfileService>]
public class UserProfileService(UserManager<SampleUser> userManager, IUserProfileRepository repository) : IUserProfileService
{
    public async Task<UserProfileEditModel> GetUserProfileEditModelAsync(ClaimsPrincipal principal)
    {
        var user = await GetUserAsync(principal);
        return new UserProfileEditModel { PhoneNumber = user.PhoneNumber };
    }

    public async Task<UserProfileEditResult> UpdateUserAsync(UserProfileEditModel editModel, ClaimsPrincipal principal)
    {
        var user = await GetUserAsync(principal);
        return await repository.UpdateUserProfileAsync(editModel.ToUserProfileModel(user.PhoneNumber), user);
    }

    private async Task<SampleUser> GetUserAsync(ClaimsPrincipal principal)
    {
        var user = await userManager.GetUserAsync(principal);
        if (user == null)
            ScopeContext.Problem.NotFound("User not found");

        return user;
    }
}

public class UserProfileEditModel
{
    private readonly bool _phoneNumberSubmitted;

    [Phone]
    [Display(Name = "Phone Number (optional)")]
    [Personal]
    public string? PhoneNumber
    {
        get;
        init
        {
            // MVC binds a blank field to null and skips the setter for an omitted field.
            _phoneNumberSubmitted = true;
            field = value;
        }
    }

    [Display(Name = "Slim UI")] public bool SlimUI { get; set; }

    public UserProfileModel ToUserProfileModel(string? currentPhoneNumber) => new()
    {
        PhoneNumber = _phoneNumberSubmitted ? PhoneNumber : currentPhoneNumber,
        SlimUI = SlimUI
    };
}
