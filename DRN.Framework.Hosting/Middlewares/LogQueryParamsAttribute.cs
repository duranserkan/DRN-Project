using System.Collections.Frozen;

namespace DRN.Framework.Hosting.Middlewares;

/// <summary>Selects the query parameter names captured in scoped request logs. An empty list excludes all names.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class LogQueryParamsAttribute(params string[] names) : Attribute
{
    internal FrozenSet<string> Names { get; } = names.ToFrozenSet(StringComparer.OrdinalIgnoreCase);
}
