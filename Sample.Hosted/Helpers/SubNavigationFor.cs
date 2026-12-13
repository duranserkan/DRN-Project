using Sample.Hosted.Pages.Shared.Models;
using Sample.Hosted.Pages.User.Profile.Models;

namespace Sample.Hosted.Helpers;

public static partial class Get
{
    public static partial class SubNavigation
    {
        public static DefaultSubNavigationCollection DefaultSubNavigationCollection { get; } = new();
        public static ProfileSubNavigationCollection ProfileSubNavigationCollection { get; } = new();
    }
}
