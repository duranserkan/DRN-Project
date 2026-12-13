using DRN.Framework.Hosting.Endpoints;

namespace Sample.Hosted.Helpers;

public static partial class Get
{
    public static partial class Csp
    {
        public const string SelfPolicy = CspFor.CspPolicySelf;
        public const string InlinePolicy = CspFor.CspPolicyInline;
        public const string SwaggerPolicy = CspFor.CspPolicySwagger;
    }
}
