using DRN.Framework.Hosting.Auth;
using DRN.Framework.Hosting.Auth.Policies;
using DRN.Framework.Utils.Auth.MFA;
using Microsoft.AspNetCore.Authentication;

namespace DRN.Framework.Hosting.Middlewares;

public class MfaExemptionMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext httpContext, IScopedUser scopedUser, MfaExemptionOptions exemptionOptions)
    {
        var concreteUser = scopedUser as ScopedUser;
        concreteUser?.SetExemption(null);
        MfaPolicyProof.SetSelected(httpContext, []);

        List<SelectedMfaProof>? proofs = null;
        if (exemptionOptions.ExemptAuthSchemes.Count > 0 && await MfaPolicyProof.ResolvePolicyAsync(httpContext) is { } policy)
        {
            var claims = httpContext.RequestServices.GetService<AuthenticationClaimConfig>();
            foreach (var selected in await MfaPolicyProof.GetSchemesAsync(httpContext, policy))
            {
                var ticket = (await httpContext.AuthenticateAsync(selected)).Ticket;
                if (ticket == null) continue;

                var scheme = ResolveExemptScheme(exemptionOptions, selected, ticket.AuthenticationScheme);
                if (scheme != null && MfaPrincipal.HasSingleAccount(ticket.Principal, claims) && !MfaPrincipal.IsRestricted(ticket.Principal))
                    (proofs ??= [with(1)]).Add(new SelectedMfaProof(selected, scheme, ticket.Principal));
            }
        }

        if (proofs != null)
        {
            MfaPolicyProof.SetSelected(httpContext, proofs);
            // Compatibility projection only. Authorization uses all policy-selected proofs.
            if (proofs.Count == 1)
                concreteUser?.SetExemption(proofs[0].Scheme, proofs[0].Principal);
        }

        await next(httpContext);
    }

    private static string? ResolveExemptScheme(MfaExemptionOptions options, string selected, string authenticated)
    {
        // A selected forwarding scheme can authenticate through an eligible concrete handler.
        if (options.ExemptAuthSchemes.Contains(selected)) return selected;
        return options.ExemptAuthSchemes.Contains(authenticated) ? authenticated : null;
    }
}
