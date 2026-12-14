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
        var proofs = new List<(string SelectedScheme, ExemptionProof Proof)>();
        MfaPolicyProof.SetSelected(httpContext, proofs);

        var exemptions = exemptionOptions.ExemptAuthSchemes;
        if (exemptions.Count > 0 && await MfaPolicyProof.ResolvePolicyAsync(httpContext) is { } policy)
        {
            var claims = httpContext.RequestServices.GetService<AuthenticationClaimConfig>();
            foreach (var selected in await MfaPolicyProof.GetSchemesAsync(httpContext, policy))
            {
                var ticket = (await httpContext.AuthenticateAsync(selected)).Ticket;
                if (ticket == null) continue;

                var scheme = ResolveExemptScheme(selected, ticket.AuthenticationScheme);
                if (scheme != null && MfaPrincipal.HasSingleAccount(ticket.Principal, claims) && !MfaPrincipal.IsRestricted(ticket.Principal))
                    proofs.Add((selected, new ExemptionProof(scheme, ticket.Principal)));
            }
        }

        // Compatibility projection only. Authorization uses all policy-selected proofs.
        if (proofs.Count == 1)
            concreteUser?.SetExemption(proofs[0].Proof.Scheme, proofs[0].Proof.Principal);

        await next(httpContext);

        string? ResolveExemptScheme(string selected, string authenticated)
        {
            // A selected forwarding scheme can authenticate through an eligible concrete handler.
            if (exemptions.Contains(selected)) return selected;
            return exemptions.Contains(authenticated) ? authenticated : null;
        }
    }
}
