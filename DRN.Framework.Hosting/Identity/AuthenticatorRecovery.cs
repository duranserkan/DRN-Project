using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DRN.Framework.Hosting.Auth;
using DRN.Framework.Hosting.Identity.Services;
using DRN.Framework.Hosting.Logging;
using DRN.Framework.SharedKernel.Attributes;
using DRN.Framework.Utils.Auth.MFA;
using DRN.Framework.Utils.Logging;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.UI.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DRN.Framework.Hosting.Identity;

public enum AuthenticatorRecoveryStatus { Rejected, Unavailable, Issued, Ready, Replaced }

public sealed class AuthenticatorRecoveryResult
{
    internal AuthenticatorRecoveryResult(AuthenticatorRecoveryStatus status) => Status = status;

    public AuthenticatorRecoveryStatus Status { get; }
    [Sensitive] public string? SharedKey { get; internal init; }
    [Sensitive] public string? AuthenticatorUri { get; internal init; }
    [Sensitive] public string? Ticket { get; internal init; }
    public bool LockedOut { get; internal init; }
}

internal static class AuthenticatorRecoveryApproval
{
    internal const int LifetimeMinutes = 10;
    private const string Subject = "Replace your authenticator";
    private static readonly string Reminder = $" under {Subject} within {LifetimeMinutes} minutes. Never share this code. " +
                                              "If you did not request this, contact your administrator immediately.";

    internal static Task SendAsync(IEmailSender sender, string address, string code)
    {
        const string prefix = "An administrator approved an authenticator replacement. Sign in with your password and enter ";
        var html = $"{prefix}<code>{code}</code>{Reminder}";
        return sender is SmtpEmailSender smtp
            ? smtp.SendMultipartAsync(address, Subject, html, prefix + code + Reminder)
            : sender.SendEmailAsync(address, Subject, html);
    }
}

/// <summary>Administrator-approved authenticator replacement during a pending password sign-in.</summary>
public sealed class AuthenticatorRecovery<TUser>(SignInManager<TUser> manager, AuthenticationClaimConfig claims,
    IOptions<DrnIdentityOptions> options, IDataProtectionProvider protection, TimeProvider clock) where TUser : class
{
    private const int CredentialLength = 32;

    private UserManager<TUser> Users => manager.UserManager;
    private HttpContext Http => manager.Context;

    private readonly record struct VerifiedAccount(TUser User, string Id);

    private sealed class ReplacementWriteException(Exception cause)
        : InvalidOperationException("Unable to save the verified authenticator replacement.", cause);

    // A single protected token changes purpose when the emailed code is exchanged for a setup ticket.
    private sealed class Grant
    {
        public required DateTimeOffset Issued { get; init; }
        [Sensitive] public required string SecurityStamp { get; init; }
        [Sensitive] public required byte[] CredentialHash { get; init; }
        [Sensitive] public string? ReplacementKey { get; set; }
        public int AttemptsLeft { get; set; } = 5;
    }

    /// <summary>Require the administrator's own unused authenticator code. Send only to the target's confirmed address.</summary>
    public async Task<AuthenticatorRecoveryStatus> IssueAsync(string email, string twoFactorCode)
    {
        string? auditId = null;
        try
        {
            var current = await CurrentAccountAsync();
            auditId = current?.Id;
            if (current is not { } actor || !IdentityApiHelper.IsValidEmail(email))
                return Audit(auditId, AuthenticatorRecoveryStatus.Rejected, "recovery_approval_denied");

            var proof = await VerifyAdministratorAsync(actor.User, twoFactorCode);
            if (proof != FactorChangeStatus.Applied)
                return Audit(actor.Id, proof == FactorChangeStatus.Unavailable
                    ? AuthenticatorRecoveryStatus.Unavailable : AuthenticatorRecoveryStatus.Rejected, "recovery_approval_failed");

            AuthAuditLogging.LogEvent(manager.Logger, actor.Id, HostingLogEvents.IdentityRecovery,
                "verified", "recovery_administrator_verified", LogLevel.Warning, Http);
            auditId = null;
            var target = await Users.FindByEmailAsync(email);
            if (target == null) return Audit(null, AuthenticatorRecoveryStatus.Rejected, "recovery_target_denied");
            auditId = await Users.GetUserIdAsync(target);
            if (auditId == actor.Id)
                return Audit(auditId, AuthenticatorRecoveryStatus.Rejected, "recovery_target_denied");

            var sender = Http.RequestServices.GetRequiredService<IEmailSender>();
            if (sender is NoOpEmailSender)
                return Audit(auditId, AuthenticatorRecoveryStatus.Unavailable, "recovery_delivery_unavailable");
            var code = RandomNumberGenerator.GetHexString(CredentialLength);
            var recipient = new VerifiedAccount(target, auditId);
            var address = await AttemptStore().ExecuteAttemptAsync(target, () => IssueGrantAsync(recipient, code), Http.RequestAborted);
            if (address == null)
                return Audit(auditId, AuthenticatorRecoveryStatus.Rejected, "recovery_target_denied");

            Audit(auditId, AuthenticatorRecoveryStatus.Issued, "recovery_issued");
            try
            {
                await IdentityEmailDelivery.SendAsync(Http, () => AuthenticatorRecoveryApproval.SendAsync(sender, address, code));
            }
            catch (OperationCanceledException)
            {
                Audit(auditId, AuthenticatorRecoveryStatus.Unavailable, "recovery_delivery_canceled");
                throw;
            }
            return AuthenticatorRecoveryStatus.Issued;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Audit(auditId, AuthenticatorRecoveryStatus.Unavailable,
                ex is SmtpDeliveryException ? "recovery_delivery_failed" : "recovery_issuance_unavailable",
                userIdUnavailable: auditId == null);
        }
    }

    private async Task<FactorChangeStatus> VerifyAdministratorAsync(TUser actor, string code)
    {
        var role = options.Value.AuthenticatorRecoveryRole;
        if (string.IsNullOrWhiteSpace(role) || !MfaPrincipal.IsCompleted(Http.User, claims) ||
            !Http.User.IsInRole(role) || !await Users.GetTwoFactorEnabledAsync(actor))
            return FactorChangeStatus.Rejected;
        if (!Users.SupportsUserRole) return FactorChangeStatus.Unavailable;

        var proof = await IdentityFactorProof.ApplyAsync(Http, manager, actor, code, FactorChange.VerifyAdministrator);
        if (proof.Status != FactorChangeStatus.Applied) return proof.Status;
        // A demotion need not rotate the stamp. Check the stored role after fresh proof.
        return await Users.IsInRoleAsync(actor, role) ? FactorChangeStatus.Applied : FactorChangeStatus.Rejected;
    }

    private async Task<string?> IssueGrantAsync(VerifiedAccount recipient, string code)
    {
        var target = recipient.User;
        var email = await Users.GetEmailAsync(target);
        if (!IdentityApiHelper.IsValidEmail(email) || !await IsEligibleAsync(target)) return null;

        var grant = new Grant
        {
            Issued = clock.GetUtcNow(),
            SecurityStamp = await Users.GetSecurityStampAsync(target),
            CredentialHash = new byte[SHA256.HashSizeInBytes]
        };
        HashCredential(code, grant.CredentialHash);
        await SaveAsync(target, grant, CreateProtector(recipient.Id));
        return email;
    }

    /// <summary>Exchange the emailed code once. Show the returned key only on this response.</summary>
    public Task<AuthenticatorRecoveryResult> RedeemAsync(string code) => RecoverAsync(code, null);

    /// <summary>Prove possession of the replacement authenticator, revoke previous factors and end the challenge.</summary>
    public Task<AuthenticatorRecoveryResult> ReplaceAsync(string ticket, string twoFactorCode) =>
        RecoverAsync(ticket, twoFactorCode ?? string.Empty);

    private async Task<AuthenticatorRecoveryResult> RecoverAsync(string credential, string? proof)
    {
        VerifiedAccount? account = null;
        AuthenticatorRecoveryResult result;
        try
        {
            account = await PendingAccountAsync();
            if (account is { } pending)
                result = await AttemptStore().ExecuteAttemptAsync(pending.User, () => VerifyAsync(pending, credential, proof), Http.RequestAborted);
            else result = new(AuthenticatorRecoveryStatus.Rejected);
        }
        catch (ReplacementWriteException)
        {
            // Only a verified ticket whose activation rolled back can be returned for retry.
            result = new(AuthenticatorRecoveryStatus.Unavailable) { Ticket = credential };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            result = new(AuthenticatorRecoveryStatus.Unavailable);
        }

        var reason = result.Status switch
        {
            AuthenticatorRecoveryStatus.Ready => "recovery_redeemed",
            AuthenticatorRecoveryStatus.Replaced => "authenticator_replaced",
            AuthenticatorRecoveryStatus.Unavailable => "recovery_unavailable",
            _ => proof == null ? "recovery_code_rejected" : "replacement_proof_rejected"
        };
        var userId = account?.Id;
        Audit(userId, result.Status, reason,
            userIdUnavailable: account == null && result.Status == AuthenticatorRecoveryStatus.Unavailable);
        if (!result.LockedOut && result.Status != AuthenticatorRecoveryStatus.Replaced) return result;

        if (result.LockedOut)
            AuthAuditLogging.LogEvent(manager.Logger, userId, HostingLogEvents.IdentityAccountLockedOut,
                "locked_out", "account_locked_out", LogLevel.Warning, Http);
        else if (account is { } replaced)
        {
            AuthAuditLogging.LogEvent(manager.Logger, userId, HostingLogEvents.IdentityFactorChanged,
                "replaced", reason, LogLevel.Warning, Http);
            await RegistrationEmailQueue.NotifyFactorChangeAsync(Http, Users, replaced.User, "Authenticator replaced", recoveryUserId: replaced.Id);
        }
        await IdentityMfaPolicy.SignOutBrowserAsync(Http, manager);
        AuthAuditLogging.LogEvent(manager.Logger, userId, HostingLogEvents.IdentityRevocation,
            "forced", result.LockedOut ? "lockout_sign_out" : "authenticator_replaced_sign_out", LogLevel.Warning, Http);
        return result;
    }

    private async Task<VerifiedAccount?> CurrentAccountAsync()
    {
        if (!Users.SupportsUserSecurityStamp || IdentityMfaPolicy.AccountSubject(Http.User, claims) is not { } subject ||
            await manager.ValidateSecurityStampAsync(Http.User) is not { } user) return null;
        return await Users.GetUserIdAsync(user) == subject.Value ? new VerifiedAccount(user, subject.Value) : null;
    }

    private async Task<VerifiedAccount?> PendingAccountAsync()
    {
        if (string.IsNullOrWhiteSpace(options.Value.AuthenticatorRecoveryRole) ||
            MfaPrincipal.PendingState(Http.User) is not { Challenge: true, Setup: false } ||
            await CurrentAccountAsync() is not { } account ||
            manager is not DrnSignInManager<TUser> drn ||
            await drn.GetPasswordChallengeUserAsync() is not { } pending) return null;
        return account.Id == await Users.GetUserIdAsync(pending) ? account : null;
    }

    private async Task<bool> IsEligibleAsync(TUser user) =>
        await Users.GetTwoFactorEnabledAsync(user) && await Users.IsEmailConfirmedAsync(user) &&
        await manager.CanSignInAsync(user) && await Users.GetLockoutEnabledAsync(user) && !await Users.IsLockedOutAsync(user);

    private IIdentityAttemptStore<TUser> AttemptStore()
    {
        var owner = Users.ServiceProvider.GetService<IUserStore<TUser>>();
        if (owner is not IIdentityAttemptStore<TUser> { IsAttemptActive: false } store || owner is not IStagedIdentityStore<TUser> ||
            !ReferenceEquals(owner, Http.RequestServices.GetService<IUserStore<TUser>>()) ||
            !DrnAuthenticatorTokenProvider<TUser>.IsConfigured(Users.Options))
            throw new InvalidOperationException("Authenticator recovery requires the scoped DRN Identity store and verifier.");
        return store;
    }

    private async Task<AuthenticatorRecoveryResult> VerifyAsync(VerifiedAccount account, string credential, string? proof)
    {
        var user = account.User;
        var now = clock.GetUtcNow();
        if (!await IsEligibleAsync(user)) return new(AuthenticatorRecoveryStatus.Rejected);
        var value = await Users.GetAuthenticationTokenAsync(user, IdentityFactorTokens.Provider, IdentityFactorTokens.Recovery);
        if (value == null) return new(AuthenticatorRecoveryStatus.Rejected);
        var protector = CreateProtector(account.Id);
        var grant = JsonSerializer.Deserialize<Grant>(protector.Unprotect(value));
        if (grant == null || grant.AttemptsLeft <= 0 || now < grant.Issued ||
            now >= grant.Issued.AddMinutes(AuthenticatorRecoveryApproval.LifetimeMinutes) ||
            grant.SecurityStamp != await Users.GetSecurityStampAsync(user))
            return new(AuthenticatorRecoveryStatus.Rejected);

        var activating = proof != null;
        if (activating != (grant.ReplacementKey != null))
            return new(AuthenticatorRecoveryStatus.Rejected);

        if (!MatchesCredential(credential, grant.CredentialHash))
            return await RejectAsync(user, grant, protector);

        if (grant.ReplacementKey == null)
        {
            var ticket = RandomNumberGenerator.GetHexString(CredentialLength);
            HashCredential(ticket, grant.CredentialHash);
            grant.ReplacementKey = Users.GenerateNewAuthenticatorKey();
            await SaveAsync(user, grant, protector);
            return new(AuthenticatorRecoveryStatus.Ready)
            {
                SharedKey = grant.ReplacementKey, Ticket = ticket,
                AuthenticatorUri = await IdentityAuthenticatorSetup.GenerateQrCodeUriAsync(Http, Users, user, grant.ReplacementKey)
            };
        }

        if (string.IsNullOrEmpty(proof)) return new(AuthenticatorRecoveryStatus.Rejected) { Ticket = credential };
        var code = DrnAuthenticatorTokenProvider<TUser>.NormalizeCode(proof);
        var marker = AuthenticatorReplay.Consume(grant.ReplacementKey, code, now, null);
        if (marker == null)
        {
            var lockedOut = await IdentityFactorProof.RecordFailureAsync(Users, user);
            return await RejectAsync(user, grant, protector, credential, lockedOut);
        }
        try
        {
            await ActivateAsync(user, grant.ReplacementKey, marker);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Throw through the attempt store. A later commit failure has an uncertain outcome.
            throw new ReplacementWriteException(ex);
        }
        return new(AuthenticatorRecoveryStatus.Replaced);
    }

    private async Task ActivateAsync(TUser user, string key, string marker)
    {
        var store = Http.RequestServices.GetRequiredService<IUserStore<TUser>>();
        var factors = (IStagedIdentityStore<TUser>)store;
        var tokens = (IIdentityAttemptStore<TUser>)store;
        var cancellation = Http.RequestAborted;
        await factors.SetAuthenticatorKeyAsync(user, key, cancellation);
        await factors.ReplaceCodesAsync(user, [], cancellation);
        await tokens.RemoveTokenAsync(user, IdentityFactorTokens.Provider, IdentityFactorTokens.Recovery, cancellation);
        RequireSuccess(await Users.UpdateSecurityStampAsync(user));
        // Key rotation deletes the previous replay row. Save that deletion before inserting the new marker.
        RequireSuccess(await Users.SetAuthenticationTokenAsync(user, AuthenticatorReplay.Provider, AuthenticatorReplay.Name, marker));
        RequireSuccess(await Users.ResetAccessFailedCountAsync(user));
    }

    private async Task<AuthenticatorRecoveryResult> RejectAsync(TUser user, Grant grant, IDataProtector protector,
        string? retryTicket = null, bool lockedOut = false)
    {
        if (--grant.AttemptsLeft == 0)
            RequireSuccess(await Users.RemoveAuthenticationTokenAsync(user, IdentityFactorTokens.Provider, IdentityFactorTokens.Recovery));
        else
            await SaveAsync(user, grant, protector);
        return new(AuthenticatorRecoveryStatus.Rejected)
        {
            LockedOut = lockedOut,
            Ticket = !lockedOut && grant.AttemptsLeft > 0 ? retryTicket : null
        };
    }

    private async Task SaveAsync(TUser user, Grant grant, IDataProtector protector)
    {
        var value = protector.Protect(JsonSerializer.Serialize(grant));
        RequireSuccess(await Users.SetAuthenticationTokenAsync(user, IdentityFactorTokens.Provider, IdentityFactorTokens.Recovery, value));
    }

    private IDataProtector CreateProtector(string userId) =>
        protection.CreateProtector("DRN.Identity.AuthenticatorRecovery.v1", typeof(TUser).FullName!, userId);

    private static bool MatchesCredential(string credential, ReadOnlySpan<byte> expected)
    {
        if (credential is not { Length: CredentialLength }) return false;
        Span<byte> actual = stackalloc byte[SHA256.HashSizeInBytes];
        try
        {
            HashCredential(credential, actual);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(actual);
        }
    }

    private static void HashCredential(string credential, Span<byte> destination)
    {
        Span<byte> bytes = stackalloc byte[Encoding.UTF8.GetMaxByteCount(CredentialLength)];
        try
        {
            var written = Encoding.UTF8.GetBytes(credential, bytes);
            SHA256.HashData(bytes[..written], destination);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    private static void RequireSuccess(IdentityResult result)
    {
        if (!result.Succeeded) throw new FactorWriteException(result);
    }

    private AuthenticatorRecoveryStatus Audit(string? userId, AuthenticatorRecoveryStatus status, string reason,
        bool userIdUnavailable = false)
    {
        AuthAuditLogging.EmitAuditEvent(manager.Logger, AuthAuditLogging.NormalizeUserId(userId),
            new ScopeEvent(HostingLogEvents.IdentityRecovery, status.ToString(), reason), LogLevel.Warning,
            AuthAuditLogging.TryGetScopedLog(Http), userIdUnavailable: userIdUnavailable);
        return status;
    }
}
