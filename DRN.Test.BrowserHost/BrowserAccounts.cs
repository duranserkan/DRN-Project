using System.Security.Claims;
using System.Xml.Linq;
using DRN.Framework.SharedKernel.Attributes;
using DRN.Framework.Testing.Contexts.Mailpit;
using DRN.Test.Integration.Helpers;
using DRN.Test.Integration.Tests.Sample.Pages.Helpers;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Hosting;
using Sample.Domain.SampleIdentity.Users;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;

namespace DRN.Test.BrowserHost;

internal sealed class BrowserAccounts
{
    private readonly Dictionary<string, Account> _accounts = [with(StringComparer.Ordinal)];
    private readonly HashSet<string> _consumed = [with(StringComparer.Ordinal)];
    private readonly MfaTestClock _clock;
    private readonly MailpitInbox _inbox;
    private readonly string _suite;

    internal IServiceProvider Services { get; }
    internal Uri Origin { get; }

    private BrowserAccounts(string suite, IServiceProvider services, Uri origin, MailpitInbox inbox, MfaTestClock clock)
    {
        _suite = suite;
        _clock = clock;
        _inbox = inbox;
        Services = services;
        Origin = origin;
    }

    internal static async Task<BrowserAccounts> StartAsync(DrnTestContext context, string connectionString,
        string suite, CancellationToken token)
    {
        var inbox = await context.ContainerContext.Mailpit.StartAsync(cancellationToken: token);
        var admin = suite == "admin" ? CredentialsProvider.GenerateCredentials() : null;
        var clock = new MfaTestClock();
        var host = await RazorApplication.StartAsync<SampleProgram>(context, Environments.Development, token,
            connectionString, inbox, clock, admin?.EmailAddress, laxApplicationCookie: suite == "lax");

        var suiteAccounts = new BrowserAccounts(suite, host.Services, host.ClientOptions.BaseAddress, inbox, clock);
        if (admin != null)
            suiteAccounts._accounts.Add("admin", new Account(admin.EmailAddress, admin.Password, ""));
        return suiteAccounts;
    }

    internal async Task<object> ResolveAsync(string operation, string slot, string? value, CancellationToken token)
    {
        if (operation == "account")
        {
            if (!_accounts.TryGetValue(slot, out var account))
            {
                account = await CreateAccountAsync(slot);
                _accounts.Add(slot, account);
            }
            return account;
        }

        var email = _accounts[slot].Email;
        return operation switch
        {
            "totp" => await NextCodeAsync(email, slot, value),
            "confirm" => await ReadMailAsync(email, "Confirm your email address for Sample", Get.Page.User.ConfirmEmail, token),
            "reset" => await ReadMailAsync(email, "Set or reset your password", Get.Page.User.ResetPassword, token),
            "replacement" when slot == "target" => await ReadMailAsync(email, "Replace your authenticator", null, token),
            _ => throw new ArgumentException("Unsupported browser operation.")
        };
    }

    private async Task<Account> CreateAccountAsync(string slot)
    {
        var allowed = _suite switch
        {
            "shell" => slot is "reader" or "navigation" or "developer",
            "lax" => slot == "navigation",
            "profile" => slot is "picture" or "edit" or "other",
            "identity" => slot is "signup" or "unconfirmed" or "recovery",
            "admin" => slot == "target",
            _ => false
        };
        if (!allowed) throw new ArgumentException("Unknown account slot.");

        var credentials = CredentialsProvider.GenerateCredentials();
        var email = credentials.EmailAddress;
        if (slot == "signup") return new Account(email, credentials.Password, "");

        using var scope = Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        if (slot == "unconfirmed")
        {
            var created = await users.CreateAsync(new SampleUser { Email = email, UserName = email });
            if (!created.Succeeded) throw new InvalidOperationException("Unconfirmed account creation failed.");
            return new Account(email, credentials.Password, "");
        }

        var seeded = await PageTestHelper.CreateMfaUserAsync(users, credentials);
        if (slot == "developer")
        {
            var granted = await users.AddClaimAsync(seeded.User, new Claim(UserClaims.TestPagesAccess, "true"));
            if (!granted.Succeeded) throw new InvalidOperationException("Developer grant failed.");
        }
        var codes = await users.GenerateNewTwoFactorRecoveryCodesAsync(seeded.User, 1);
        return new Account(email, credentials.Password, codes!.Single());
    }

    private async Task<string> NextCodeAsync(string email, string slot, string? key)
    {
        if (string.IsNullOrEmpty(key))
        {
            using var scope = Services.CreateScope();
            var users = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
            var user = await users.FindByEmailAsync(email);
            key = await users.GetAuthenticatorKeyAsync(user ?? throw new InvalidOperationException());
        }
        else if (slot is not ("signup" or "admin" or "target"))
            throw new ArgumentException("Unexpected setup key.");

        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        return _clock.Next(key.Replace(" ", "", StringComparison.Ordinal).ToUpperInvariant());
    }

    private async Task<string> ReadMailAsync(string email, string subject, string? page, CancellationToken token)
    {
        var summary = await _inbox.WaitForMessageAsync(item => item.Subject == subject &&
            item.To is [var recipient] && recipient.Address == email && !_consumed.Contains(item.Id),
            TimeSpan.FromSeconds(15), token);
        var message = await _inbox.GetMessageAsync(summary.Id, token);
        _consumed.Add(summary.Id);
        var body = XElement.Parse($"<body>{message.Html}</body>");
        if (page == null) return body.Descendants("code").Single().Value;

        var link = new Uri(body.Descendants("a").Single().Attribute("href")!.Value, UriKind.Absolute);
        if (link.GetLeftPart(UriPartial.Authority) != Origin.GetLeftPart(UriPartial.Authority) ||
            link.AbsolutePath != page || link.Query.Length == 0 || link.Fragment.Length != 0)
            throw new InvalidOperationException("Unexpected email link.");
        return link.AbsoluteUri;
    }

    private sealed record Account([property: Personal] string Email, [property: Sensitive] string Password,
        [property: Sensitive] string RecoveryCode)
    {
        public override string ToString() => nameof(Account);
    }
}
