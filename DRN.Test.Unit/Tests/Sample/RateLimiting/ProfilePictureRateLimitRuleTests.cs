using DRN.Framework.Hosting.RateLimiting;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Sample.Hosted.Helpers;
using Sample.Hosted.RateLimiting;

namespace DRN.Test.Unit.Tests.Sample.RateLimiting;

public class ProfilePictureRateLimitRuleTests
{
    [Theory]
    [DataInlineUnit(null, 2)]
    [DataInlineUnit("3", 3)]
    public async Task Picture_Posts_Should_Share_Permits_Without_Queuing_And_Keep_The_User_Quota(
        string? configured, int expectedPermits)
    {
        using var settings = SettingsProvider.Development();
        if (configured != null)
            settings.Configuration["ProfilePicture:MaxConcurrentUploads"] = configured;

        var services = new ServiceCollection()
            .AddSingleton<IAppSettings>(settings)
            .AddSingleton<ISingletonRateLimitRule>(new DefaultPostAuthRateLimitRule(settings.Features))
            .AddSingleton<RateLimitRuleRegistry>();
        services.AddServicesWithAttributes(typeof(ProfilePictureRateLimitRule).Assembly);
        await using var provider = services.BuildServiceProvider();
        using var limiter = RateLimitRuleChainFactory.Create(provider.GetRequiredService<RateLimitRuleRegistry>(),
            RateLimitRulePhase.PostAuth, static (rule, context) => rule.EvaluatePostAuth(context));

        var picture = Get.Page.User.Profile.Picture;
        var first = Request(picture, HttpMethods.Post, "first");
        using var held = limiter.AttemptAcquire(first);
        held.IsAcquired.Should().BeTrue();
        first.GetRateLimitRuleMatch()!.Value.Rule.Should().BeOfType<DefaultPostAuthRateLimitRule>();
        using (var second = limiter.AttemptAcquire(Request(picture, HttpMethods.Post, "second"), expectedPermits - 1))
        {
            second.IsAcquired.Should().BeTrue();
            var third = Request(picture, HttpMethods.Post, "third");
            var pending = limiter.AcquireAsync(third).AsTask();
            pending.IsCompletedSuccessfully.Should().BeTrue();
            using var rejected = await pending;
            rejected.IsAcquired.Should().BeFalse();
            third.GetRejectedRateLimitRuleMatch()!.Value.Rule.Should().BeOfType<ProfilePictureRateLimitRule>();

            using var read = limiter.AttemptAcquire(Request(picture, HttpMethods.Get, "third"));
            using var edit = limiter.AttemptAcquire(Request(Get.Page.User.Profile.Edit, HttpMethods.Post, "third"));
            read.IsAcquired.Should().BeTrue();
            edit.IsAcquired.Should().BeTrue();
        }

        using var retry = limiter.AttemptAcquire(Request(picture, HttpMethods.Post, "third"));
        retry.IsAcquired.Should().BeTrue();

        DefaultHttpContext Request(string page, string method, string userId)
        {
            var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, userId)], "Test");
            var http = new DefaultHttpContext { RequestServices = provider, User = new ClaimsPrincipal(identity) };
            http.Request.Method = method;
            var descriptor = new PageActionDescriptor { ViewEnginePath = page, RelativePath = $"/Pages{page}.cshtml" };
            http.SetEndpoint(new Endpoint(null, new EndpointMetadataCollection(descriptor), page));
            return http;
        }
    }

    [Theory]
    [DataInlineUnit("0")]
    [DataInlineUnit("-1")]
    public void Picture_Upload_Concurrency_Should_Reject_Nonpositive_Limits(string configured)
    {
        using var settings = SettingsProvider.Development();
        settings.Configuration["ProfilePicture:MaxConcurrentUploads"] = configured;

        var create = () => new ProfilePictureRateLimitRule(settings);

        create.Should().Throw<ConfigurationException>().WithMessage("*ProfilePicture:MaxConcurrentUploads*");
    }
}
