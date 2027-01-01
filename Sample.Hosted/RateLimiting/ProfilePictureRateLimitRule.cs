using DRN.Framework.Hosting.RateLimiting;
using DRN.Framework.Utils.Settings;

namespace Sample.Hosted.RateLimiting;

public sealed class ProfilePictureRateLimitRule : SingletonRateLimitRule
{
    private readonly RateLimitRuleResult _uploads;

    public ProfilePictureRateLimitRule(IAppSettings settings)
    {
        const string key = "ProfilePicture:MaxConcurrentUploads";
        var permits = settings.GetValue(key, 2);
        if (permits <= 0)
            throw ExceptionFor.Configuration($"{key} must be positive.");

        // Native bitmap memory is shared across accounts in this process.
        _uploads = RateLimitRuleResult.ConcurrencyLimiter("profile-picture", _ => new()
        {
            PermitLimit = permits,
            QueueLimit = 0
        });
    }

    public override RateLimitRuleResult? EvaluatePostAuth(HttpContext context) =>
        HttpMethods.IsPost(context.Request.Method) &&
        context.GetEndpoint()?.Metadata.GetMetadata<PageActionDescriptor>()?.ViewEnginePath == Get.Page.User.Profile.Picture
            ? _uploads
            : null;
}
