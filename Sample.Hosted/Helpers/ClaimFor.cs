using Sample.Domain.SampleIdentity.Users;

namespace Sample.Hosted.Helpers;

public static partial class Get
{
    public static partial class Claim
    {
        public static class Profile
        {
            public static int PPVersion => ScopeContext.GetClaimParameter<int>(UserClaims.PPVersion);
            public static bool SlimUi => ScopeContext.IsClaimFlagEnabled(UserClaims.SlimUI);
        }

        public static class Account
        {
            public static Guid? Id => ReadId(UserClaims.AccountId);
        }

        public static class Tenant
        {
            public static Guid? Id => ReadId(UserClaims.TenantId);
        }

        private static Guid? ReadId(string claimType) =>
            Guid.TryParse(ScopeContext.User.GetClaimValue(claimType), out var id) ? id : null;
    }
}
