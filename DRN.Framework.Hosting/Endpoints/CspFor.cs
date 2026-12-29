namespace DRN.Framework.Hosting.Endpoints;

[SuppressMessage("SonarQube", "S2325", Justification = "The Get.Csp accessor exposes policy names through a CspFor instance.")]
public class CspFor
{
    public const string CspPolicyName = nameof(CspPolicyName);
    public const string CspPolicySelf = nameof(CspPolicySelf);
    public const string CspPolicyInline = nameof(CspPolicyInline);
    public const string CspPolicySwagger = nameof(CspPolicySwagger);

    [SuppressMessage("Performance", "CA1822", Justification = "Preserve the public Get.Csp.SelfPolicy instance accessor.")]
    public string SelfPolicy => CspPolicySelf;

    [SuppressMessage("Performance", "CA1822", Justification = "Preserve the public Get.Csp.InlinePolicy instance accessor.")]
    public string InlinePolicy => CspPolicyInline;

    /// <summary>Select a policy by its exact, application-controlled name before the response starts.</summary>
    /// <exception cref="InvalidOperationException">The response headers have already been sent.</exception>
    public static void Use(HttpContext context, string name)
    {
        if (context.Response.HasStarted)
            throw new InvalidOperationException("Select the content security policy before the response starts.");

        context.Items[CspPolicyName] = name;
    }

    /// <summary>Allow same-origin external scripts. Inline scripts, including those with nonce attributes, are blocked.</summary>
    public static void UseSelf(HttpContext context) => Use(context, CspPolicySelf);

    /// <summary>Allow same-origin and inline scripts only on a response that requires this exception.</summary>
    public static void UseInline(HttpContext context) => Use(context, CspPolicyInline);
}
