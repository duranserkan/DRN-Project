using System.Net;
using DRN.Framework.Hosting.Identity.Services;
using DRN.Framework.SharedKernel;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.UI.Services;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Options;

namespace DRN.Framework.Hosting.Identity;

internal sealed class IdentityMessageSender<TUser>(IEmailSender transport, IOptions<IdentityConfirmationOptions> options,
    IHttpContextAccessor? accessor = null)
    : IEmailSender<TUser> where TUser : class
{
    internal bool UsesSmtpTransport => transport is SmtpEmailSender;

    public Task SendConfirmationLinkAsync(TUser user, string email, string confirmationLink) =>
        SendActionAsync(email, options.Value.Subject, "Confirm your email address",
            "Open the link below, then confirm your address on the next page.",
            WebUtility.HtmlDecode(confirmationLink));

    public Task SendPasswordResetLinkAsync(TUser user, string email, string resetLink) =>
        SendActionAsync(email, "Reset your password", "Reset your password",
            "Open the password form to choose a new password.", WebUtility.HtmlDecode(resetLink));

    public Task SendPasswordResetCodeAsync(TUser user, string email, string resetCode)
    {
        var http = accessor?.HttpContext;
        var page = http?.RequestServices.GetService<IOptions<DrnPageOptions>>()?.Value.Confirmation.ResetPasswordPage;
        const string subject = "Set or reset your password";
        var code = WebUtility.HtmlDecode(resetCode);
        if (http == null || page == null)
            return SendActionAsync(email, subject, "Set a new password",
                "Enter this code to set or reset your password.", null, code);

        var values = new RouteValueDictionary { ["ticket"] = PasswordResetLink.CreateTicket<TUser>(http.RequestServices, email, code) };
        var url = http.RequestServices.GetRequiredService<LinkGenerator>().GetUriByPage(http, page, values: values)
            ?? throw ExceptionFor.Configuration($"Map the password reset page '{page}'.");
        return SendActionAsync(email, subject, "Set a new password",
            "Use this private link to choose your password. It stops working after you save a new password.", url);
    }

    private Task SendActionAsync(string email, string subject, string action, string instructions, string? url, string? code = null)
    {
        const string notice = "If you didn’t request this, you can ignore this email.";
        var codeBlock = code == null ? "" : $"""
            <pre style="padding:16px;background:#f1f5f9;border-radius:6px;font:14px/1.5 monospace;white-space:pre-wrap;overflow-wrap:anywhere;word-break:break-all">{WebUtility.HtmlEncode(code)}</pre>
            """;
        var button = url == null ? "" : $"""
            <a href="{WebUtility.HtmlEncode(url)}" style="display:inline-block;padding:12px 20px;background:#0750bc;color:#fff;font-weight:600;text-decoration:none;border-radius:6px">{action}</a>
            """;
        var html = $"""
            <div style="max-width:520px;margin:0 auto;padding:24px;font:16px/1.5 Arial,sans-serif;color:#212529">
                <h1 style="font-size:24px;line-height:1.25;margin:0 0 16px">{action}</h1>
                <p style="margin:0 0 20px">{instructions}</p>
                {codeBlock}
                {button}
                <p style="margin:24px 0 0;padding-top:16px;border-top:1px solid #dee2e6;color:#495057;font-size:14px">{notice}</p>
            </div>
            """;
        var text = $"{action}\n\n{instructions}\n\n";
        if (code != null) text += $"{code}\n\n";
        if (url != null) text += $"{url}\n\n";
        return SendAsync(email, subject, html, text + notice);
    }

    internal Task NotifyChangeAsync(string email)
    {
        const string notice = "A change to your sign-in email was requested. If this was not you, contact support and secure your account.";
        return SendAsync(email, "Email change requested", notice, notice);
    }

    private Task SendAsync(string email, string subject, string html, string text) => transport is SmtpEmailSender smtp
        ? smtp.SendMultipartAsync(email, subject, html, text)
        : transport.SendEmailAsync(email, subject, html);
}
