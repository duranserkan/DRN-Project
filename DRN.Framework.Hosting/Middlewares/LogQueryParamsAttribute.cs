using System.Collections.Frozen;

namespace DRN.Framework.Hosting.Middlewares;

/// <summary>Selects which query parameter values appear in scoped request logs. Other parameters appear by name only.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class LogQueryParamsAttribute(params string[] names) : Attribute
{
    internal FrozenSet<string> Names { get; } = (names ?? [])
        .Where(static name => !string.IsNullOrWhiteSpace(name))
        .ToFrozenSet(StringComparer.OrdinalIgnoreCase);
}
