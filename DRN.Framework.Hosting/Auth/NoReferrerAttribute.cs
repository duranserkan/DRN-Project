namespace DRN.Framework.Hosting.Auth;

/// <summary>Marks an endpoint so security headers emit <c>Referrer-Policy: no-referrer</c>.</summary>
public interface INoReferrerMetadata;

/// <summary>Requests <c>Referrer-Policy: no-referrer</c> on decorated endpoints, such as OIDC callbacks or confirmation links.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, Inherited = true)]
public sealed class NoReferrerAttribute : Attribute, INoReferrerMetadata;
