using Sample.Domain.SampleIdentity.Users;
using Sample.Hosted.Settings;

namespace Sample.Hosted.Helpers;

public static partial class Get
{
    public static partial class Policy
    {
        public const string DeveloperException = DeveloperExceptionAccess.Policy;
        public const string SwaggerAccess = UserClaims.SwaggerAccess;
        public const string TestPagesAccess = UserClaims.TestPagesAccess;
        public const string QaApi = IdentitySettings.QaApiPolicy;
    }
}
