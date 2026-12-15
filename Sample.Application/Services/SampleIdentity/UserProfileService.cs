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
        return new UserProfileEditModel { PhoneNumber = user.PhoneNumber ?? string.Empty };
    }

    public async Task<UserProfileEditResult> UpdateUserAsync(UserProfileEditModel editModel, ClaimsPrincipal principal)
    {
        var user = await GetUserAsync(principal);
        return await repository.UpdateUserProfileAsync(editModel.ToUserProfileModel(), user);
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
    [Phone]
    [Display(Name = "Phone Number")]
    [Required]
    [Personal]
    public string PhoneNumber { get; init; } = string.Empty;

    [Display(Name = "Slim UI")] public bool SlimUI { get; set; }

    public UserProfileModel ToUserProfileModel() => new()
    {
        PhoneNumber = PhoneNumber,
        SlimUI = SlimUI
    };
}
