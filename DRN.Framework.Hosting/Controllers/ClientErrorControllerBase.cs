using System.ComponentModel.DataAnnotations;
using DRN.Framework.SharedKernel.Attributes;
using DRN.Framework.Utils.Logging;
using DRN.Framework.Utils.Logging.Diagnostics;
using DRN.Framework.Utils.Scope;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApplicationModels;

namespace DRN.Framework.Hosting.Controllers;

/// <summary>
/// Provides a POST action for client-side JavaScript error reports under an application-defined route.
/// </summary>
[Authorize]
[ApiController]
public abstract class ClientErrorControllerBase(IScopedLog scopedLog, IDiagnosticSanitizer sanitizer) : ControllerBase
{
    private static readonly DiagnosticCapturePolicy DefaultCapturePolicy = new(
        new DiagnosticNameExemption(DiagnosticCaptureKind.Property, "Random diagnostic correlation identifier.",
            "ClientError", nameof(ClientErrorPayload.ClientErrorId)));

    /// <summary>Gets the application-authored review metadata for scoped capture of browser error reports.</summary>
    protected virtual DiagnosticCapturePolicy CapturePolicy => DefaultCapturePolicy;

    /// <summary>Requires a scoped user ID and records an accepted report in the request log.</summary>
    [HttpPost("Report")]
    public virtual IActionResult Report([FromBody] ClientErrorPayload? payload)
    {
        if (string.IsNullOrWhiteSpace(ScopeContext.UserId))
            return Forbid();

        if (Request.Headers.TryGetValue("Sec-Fetch-Site", out var site) && site.ToString() != "same-origin")
            return Forbid();
        if (Request.Headers.TryGetValue("Origin", out var origin) &&
            !string.Equals(origin.ToString(), $"{Request.Scheme}://{Request.Host.ToUriComponent()}", StringComparison.OrdinalIgnoreCase))
            return Forbid();

        if (payload is null || string.IsNullOrWhiteSpace(payload.Message))
            return BadRequest();

        var safe = payload with
        {
            Message = sanitizer.SanitizeText(payload.Message), Source = CaptureSource(payload.Source),
            Stack = sanitizer.SanitizeText(payload.Stack), Url = CaptureUrlOrigin(payload.Url),
            UserAgent = sanitizer.SanitizeText(payload.UserAgent), Timestamp = sanitizer.SanitizeText(payload.Timestamp)
        };
        scopedLog.AddPropertiesWithPolicy("ClientError", safe, CapturePolicy);
        scopedLog.AddWarning("Client-side error reported. See the grouped ClientError fields.");

        return Ok();
    }

    private string CaptureSource(string? source)
    {
        var candidate = source?.Trim() ?? string.Empty;
        return candidate.Contains('/') || candidate.Contains('\\') || candidate.Contains('?') || candidate.Contains('#') ||
               Uri.TryCreate(candidate, UriKind.Absolute, out _)
            ? CaptureUrlOrigin(candidate)
            : sanitizer.SanitizeText(source);
    }

    private string CaptureUrlOrigin(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;

        return Uri.TryCreate(value, UriKind.Absolute, out var url) && url.Scheme is "http" or "https"
            ? sanitizer.SanitizeUrl(url.GetComponents(UriComponents.SchemeAndServer, UriFormat.UriEscaped))
            : DiagnosticSanitizer.Redacted;
    }
}

/// <summary>
/// Payload shape for client-side error reports.
/// The report action applies API model validation to this payload.
/// </summary>
public record ClientErrorPayload
{
    [StringLength(32)]
    [RegularExpression("^[a-f0-9]{32}$")]
    [Sensitive(false, Justification = "Random diagnostic correlation identifier.")]
    public string? ClientErrorId { get; init; }

    [StringLength(500)]
    public string Message { get; init; } = string.Empty;

    [StringLength(200)]
    public string Source { get; init; } = string.Empty;

    public int? Line { get; init; }
    public int? Column { get; init; }

    [StringLength(2000)]
    public string Stack { get; init; } = string.Empty;

    [StringLength(500)]
    public string Url { get; init; } = string.Empty;

    [StringLength(300)]
    public string UserAgent { get; init; } = string.Empty;

    [StringLength(30)]
    public string Timestamp { get; init; } = string.Empty;

    [Sensitive(false, Justification = "Diagnostic redaction status flag.")]
    public bool? DiagnosticRedacted { get; init; }
    public bool? DiagnosticLimited { get; init; }
}

internal sealed class ClientErrorRequestSizeConvention(int maxRequestBodyBytes) : IApplicationModelConvention
{
    public void Apply(ApplicationModel application)
    {
        foreach (var action in application.Controllers.SelectMany(controller => controller.Actions))
        {
            var method = action.ActionMethod;
            if (method.Name != nameof(ClientErrorControllerBase.Report) ||
                method.GetBaseDefinition().DeclaringType != typeof(ClientErrorControllerBase) ||
                action.Attributes.OfType<IRequestSizeLimitMetadata>().Any())
                continue;

            var limit = new RequestSizeLimitAttribute(maxRequestBodyBytes);
            // Routing reads endpoint metadata, and MVC also applies the native request-size filter.
            action.Filters.Add(limit);
            foreach (var selector in action.Selectors)
                selector.EndpointMetadata.Add(limit);
        }
    }
}
