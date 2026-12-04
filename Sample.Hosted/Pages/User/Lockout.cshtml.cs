using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace Sample.Hosted.Pages.User;

[AllowAnonymous]
public class LockoutModel(IOptions<IdentityOptions> identityOptions) : PageModel
{
    public int LockoutMinutes { get; private set; } = 1;

    public string LockoutDurationText => LockoutMinutes == 1
        ? "1 minute"
        : $"{LockoutMinutes} minutes";

    public void OnGet()
    {
        var configuredMinutes = Math.Ceiling(identityOptions.Value.Lockout.DefaultLockoutTimeSpan.TotalMinutes);
        LockoutMinutes = (int)Math.Clamp(configuredMinutes, 1, int.MaxValue);
    }
}
