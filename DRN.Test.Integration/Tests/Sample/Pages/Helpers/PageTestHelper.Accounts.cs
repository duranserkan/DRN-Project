using DRN.Framework.SharedKernel.Attributes;
using Microsoft.AspNetCore.Identity;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;

namespace DRN.Test.Integration.Tests.Sample.Pages.Helpers;

internal static partial class PageTestHelper
{
    internal static void AddStubEmailTransport(IServiceCollection services) =>
        services.AddSingleton(Substitute.For<Microsoft.AspNetCore.Identity.UI.Services.IEmailSender>());

    internal static async Task<TUser> CreateConfirmedUserAsync<TUser>(UserManager<TUser> manager, string email, string password)
        where TUser : IdentityUser, new()
    {
        var user = new TUser
        {
            UserName = email, Email = email, EmailConfirmed = true, PhoneNumberConfirmed = true
        };
        (await manager.CreateAsync(user, password)).Succeeded.Should().BeTrue();
        return user;
    }

    internal readonly record struct MfaUser([property: Sensitive] SampleUser User, [property: Sensitive] TestUserCredentials Credentials,
        [property: Sensitive] string AuthenticatorKey)
    {
        public override string ToString() => nameof(MfaUser);
    }

    public static async Task<MfaUser> CreateMfaUserAsync(
        UserManager<SampleUser> manager, TestUserCredentials? credentials = null)
    {
        credentials ??= CredentialsProvider.GenerateCredentials();
        var user = await CreateConfirmedUserAsync(manager, credentials.EmailAddress, credentials.Password);
        return new(user, credentials, await EnableMfaAsync(manager, user));
    }

    internal static async Task<string> EnableMfaAsync<TUser>(UserManager<TUser> manager, TUser user) where TUser : class
    {
        (await manager.ResetAuthenticatorKeyAsync(user)).Succeeded.Should().BeTrue();
        (await manager.SetTwoFactorEnabledAsync(user, true)).Succeeded.Should().BeTrue();
        var key = await manager.GetAuthenticatorKeyAsync(user);
        string.IsNullOrWhiteSpace(key).Should().BeFalse();
        return key!;
    }
}
