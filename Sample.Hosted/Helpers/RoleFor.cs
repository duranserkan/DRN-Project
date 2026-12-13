using Sample.Domain.SampleIdentity.Users;

namespace Sample.Hosted.Helpers;

public static partial class Get
{
    public static partial class Role
    {
        public static class System
        {
            public static bool Admin => ScopeContext.IsUserInRole(UserRoles.SystemAdmin);
        }
    }
}
